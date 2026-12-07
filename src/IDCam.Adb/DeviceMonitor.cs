using Microsoft.Extensions.Logging;

namespace IDCam.Adb;

public enum AdbStatus { Unknown, Ready, NotFound, Failed }

public sealed record MonitoredDevice(AdbDevice Device, DeviceProps? Props, StreamReadiness Readiness)
{
    /// <summary>
    /// Kunci HP fisik. HP yang sama lewat USB dan Wi-Fi punya dua serial adb tetapi satu ro.serialno.
    /// Bila belum terbaca, serial adb dipakai sehingga perangkat tidak pernah digabung secara keliru.
    /// </summary>
    public string PhysicalId => !string.IsNullOrWhiteSpace(Props?.HardwareSerial) ? Props!.HardwareSerial! : Device.Serial;
}

/// <param name="Devices">Hanya perangkat fisik, terurut deterministik (USB dahulu, lalu serial), tidak bergantung urutan adb.</param>
/// <param name="ActiveSerial">Perangkat yang ditampilkan, dipilih otomatis oleh <see cref="DeviceSelector"/>.</param>
public sealed record DeviceSnapshot(AdbStatus Status, IReadOnlyList<MonitoredDevice> Devices, string? ActiveSerial = null)
{
    public static readonly DeviceSnapshot Initial = new(AdbStatus.Unknown, Array.Empty<MonitoredDevice>());

    public MonitoredDevice? Active => ActiveSerial is null ? null : Devices.FirstOrDefault(d => d.Device.Serial == ActiveSerial);

    /// <summary>Hanya perangkat aktif yang SIAP yang boleh dipakai streaming. Perangkat offline/unauthorized tidak pernah.</summary>
    public MonitoredDevice? StreamTarget => Active is { Readiness: StreamReadiness.Ready } ready ? ready : null;

    public bool SameAs(DeviceSnapshot other)
        => Status == other.Status && ActiveSerial == other.ActiveSerial
           && Devices.Count == other.Devices.Count && Devices.SequenceEqual(other.Devices);
}

public interface IDeviceMonitor
{
    DeviceSnapshot Current { get; }

    /// <summary>Dipicu pada thread latar belakang hanya ketika snapshot berubah.</summary>
    event EventHandler<DeviceSnapshot>? Changed;

    void Start();
    Task StopAsync();

    /// <summary>Polling segera (mis. setelah connect/pair), tanpa menunggu siklus berikutnya.</summary>
    Task<AdbStatus> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Melepas perangkat dari IDCam TANPA menyentuh adb: serial ini disembunyikan dari snapshot sampai <see cref="ClearDetached"/> dipanggil atau
    /// perangkat itu hilang dari daftar adb (dicabut, lalu dicolok lagi, berarti tersedia lagi). Untuk transport yang tidak punya perintah putus di adb (USB).
    /// Tidak ada kunci, pairing, atau konfigurasi yang diubah, dan perangkat lain tidak terpengaruh.
    /// </summary>
    void Detach(string serial);

    /// <summary>Membatalkan semua <see cref="Detach"/> (pengguna menekan Connect). Berlaku pada polling berikutnya.</summary>
    void ClearDetached();
}

public sealed class DeviceMonitor : IDeviceMonitor
{
    private const int MaxPropsFailures = 3;
    private const int FailuresBeforePublish = 3; // satu timeout sesaat tidak boleh mengosongkan layar

    private readonly IAdbClient _client;
    private readonly ILogger<DeviceMonitor> _logger;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _notFoundInterval;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly Dictionary<string, DeviceProps> _props = new();
    private readonly Dictionary<string, int> _propsFailures = new();
    private readonly HashSet<string> _detached = new(StringComparer.Ordinal);   // serial yang dilepas pengguna; dijaga _detachGate
    private readonly object _detachGate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string? _activeSerial;
    private int _consecutiveFailures;

    public DeviceMonitor(IAdbClient client, ILogger<DeviceMonitor> logger)
        : this(client, logger, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)) { }

    internal DeviceMonitor(IAdbClient client, ILogger<DeviceMonitor> logger, TimeSpan interval, TimeSpan notFoundInterval)
    {
        _client = client;
        _logger = logger;
        _interval = interval;
        _notFoundInterval = notFoundInterval;
    }

    public DeviceSnapshot Current { get; private set; } = DeviceSnapshot.Initial;

    public event EventHandler<DeviceSnapshot>? Changed;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        var loop = _loop;
        if (cts is null || loop is null) return;
        cts.Cancel();
        try { await loop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Detach(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return;
        lock (_detachGate) _detached.Add(serial);
    }

    public void ClearDetached()
    {
        lock (_detachGate) _detached.Clear();
    }

    public async Task<AdbStatus> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await PollAsync(cancellationToken).ConfigureAwait(false); }
        finally { _pollGate.Release(); }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            AdbStatus status;
            try { status = await RefreshAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Polling perangkat gagal tak terduga.");
                status = AdbStatus.Failed;
            }

            failures = status == AdbStatus.Failed ? failures + 1 : 0;
            var delay = status switch
            {
                AdbStatus.NotFound => _notFoundInterval,
                AdbStatus.Failed => TimeSpan.FromMilliseconds(Math.Min(_interval.TotalMilliseconds * Math.Pow(2, failures), 10_000)),
                _ => _interval
            };

            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<AdbStatus> PollAsync(CancellationToken ct)
    {
        IReadOnlyList<AdbDevice> listed;
        try
        {
            listed = await _client.ListDevicesAsync(ct).ConfigureAwait(false);
        }
        catch (AdbException ex) when (ex.Kind == AdbErrorKind.NotFound)
        {
            _consecutiveFailures = 0;
            _activeSerial = null;
            Publish(new DeviceSnapshot(AdbStatus.NotFound, Array.Empty<MonitoredDevice>()));
            return AdbStatus.NotFound;
        }
        catch (AdbException ex)
        {
            _consecutiveFailures++;
            _logger.LogWarning("Polling adb gagal ({Kind}), kegagalan beruntun {Count}.", ex.Kind, _consecutiveFailures);
            if (_consecutiveFailures >= FailuresBeforePublish)
            {
                _activeSerial = null;
                Publish(new DeviceSnapshot(AdbStatus.Failed, Array.Empty<MonitoredDevice>()));
            }
            return AdbStatus.Failed; // pemanggil memakai ini untuk backoff; tampilan tetap pada keadaan terakhir yang valid
        }
        _consecutiveFailures = 0;

        // Lapis kedua penyaringan emulator (IAdbClient lain mungkin tidak memakai parser), plus satu serial = satu entri.
        var devices = listed
            .Where(d => !AdbDevicesParser.IsEmulatorSerial(d.Serial))
            .GroupBy(d => d.Serial, StringComparer.Ordinal)
            .Select(g => g.FirstOrDefault(d => d.State == DeviceState.Device) ?? g.First())
            .OrderBy(d => d.Kind).ThenBy(d => d.Serial, StringComparer.Ordinal)   // urutan deterministik, bukan urutan adb
            .ToList();

        // Perangkat yang dilepas pengguna tetap disembunyikan selama adb masih mendaftarkannya. Begitu hilang dari daftar (mis. kabel dicabut),
        // status lepas dihapus agar colok ulang otomatis terpilih lagi. Perangkat lain tidak terpengaruh.
        lock (_detachGate)
        {
            if (_detached.Count > 0)
            {
                var listedSerials = devices.Select(d => d.Serial).ToHashSet(StringComparer.Ordinal);
                _detached.RemoveWhere(serial => !listedSerials.Contains(serial));
                if (_detached.Count > 0) devices = devices.Where(d => !_detached.Contains(d.Serial)).ToList();
            }
        }

        // Buang cache untuk perangkat yang hilang atau tidak lagi berstatus "device".
        var active = devices.Where(d => d.State == DeviceState.Device).Select(d => d.Serial).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _props.Keys.Where(k => !active.Contains(k)).ToList()) _props.Remove(stale);
        foreach (var stale in _propsFailures.Keys.Where(k => !active.Contains(k)).ToList()) _propsFailures.Remove(stale);

        var monitored = new List<MonitoredDevice>(devices.Count);
        foreach (var device in devices)
        {
            DeviceProps? props = null;
            var failed = false;

            if (device.State == DeviceState.Device && !_props.TryGetValue(device.Serial, out props))
            {
                _propsFailures.TryGetValue(device.Serial, out var failures);
                if (failures < MaxPropsFailures)
                {
                    try
                    {
                        props = await _client.GetPropsAsync(device.Serial, ct).ConfigureAwait(false);
                        _props[device.Serial] = props;
                    }
                    catch (AdbException ex)
                    {
                        _propsFailures[device.Serial] = failures + 1;
                        _logger.LogWarning("Gagal membaca properti ponsel ({Kind}), percobaan {Attempt}.", ex.Kind, failures + 1);
                    }
                }
                else failed = true;
            }

            monitored.Add(new MonitoredDevice(device, props, DeviceReadiness.Evaluate(device, props, failed)));
        }

        _activeSerial = DeviceSelector.SelectActive(monitored, _activeSerial);
        Publish(new DeviceSnapshot(AdbStatus.Ready, monitored, _activeSerial));
        return AdbStatus.Ready;
    }

    private void Publish(DeviceSnapshot snapshot)
    {
        if (Current.SameAs(snapshot)) return;
        Current = snapshot;
        _logger.LogInformation("Perangkat berubah: status adb {Status}, {Count} perangkat.", snapshot.Status, snapshot.Devices.Count);
        try { Changed?.Invoke(this, snapshot); }
        catch (Exception ex) { _logger.LogError(ex, "Handler Changed melempar exception."); }
    }
}
