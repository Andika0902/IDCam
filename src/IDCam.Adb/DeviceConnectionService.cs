using Microsoft.Extensions.Logging;

namespace IDCam.Adb;

public enum DeviceConnectionOutcome { Connected, Disconnected, AlreadyConnected, AlreadyDisconnected, Busy, NotAvailable, Failed }

/// <param name="Success">Connect: adb mengonfirmasi perangkat berstatus "device". Disconnect: transport target tidak lagi dipakai/terdaftar.</param>
/// <param name="Message">Aman ditampilkan ke pengguna (Indonesia; diterjemahkan di batas App).</param>
public sealed record DeviceConnectionResult(bool Success, DeviceConnectionOutcome Outcome, string Message);

/// <summary>
/// Kontrol Connect/Disconnect untuk panel Perangkat. Hanya menyentuh TRANSPORT yang dimaksud:
/// <list type="bullet">
/// <item>Wi-Fi: <c>adb disconnect ip:port</c> untuk endpoint itu saja. USB dan perangkat lain tidak disentuh.</item>
/// <item>USB: adb tidak punya perintah memutus kabel secara logis, jadi perangkat dilepas dari IDCam (<see cref="IDeviceMonitor.Detach"/>) tanpa perintah adb apa pun.</item>
/// <item>Tidak pernah <c>adb kill-server</c>, tidak pernah <c>adb disconnect</c> tanpa argumen, tidak menghapus pairing Wireless Debugging atau konfigurasi tersimpan.</item>
/// </list>
/// Connect hanya berhasil setelah monitor (yang membaca adb) melihat perangkat berstatus "device". Satu operasi pada satu waktu: panggilan kedua saat
/// operasi berjalan ditolak (Busy), sehingga klik ganda tidak membuat koneksi/pemutusan ganda.
/// </summary>
public interface IDeviceConnectionService
{
    /// <summary>Memutus transport <paramref name="serial"/>. Aman bila perangkat sudah hilang (mis. USB dicabut saat tombol diproses): hasilnya sukses.</summary>
    Task<DeviceConnectionResult> DisconnectAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Menyambungkan perangkat yang tersedia: perangkat USB yang dilepas dimunculkan lagi; bila tidak ada perangkat, mencoba Wi-Fi (endpoint terakhir, atau hasil mDNS).</summary>
    Task<DeviceConnectionResult> ConnectAsync(CancellationToken cancellationToken);
}

public sealed class DeviceConnectionService : IDeviceConnectionService
{
    private readonly IAdbClient _client;
    private readonly IDeviceMonitor _monitor;
    private readonly IWifiConnectionService _wifi;
    private readonly ILogger<DeviceConnectionService> _logger;
    private const int MaxWifiCandidates = 4;   // batas percobaan per Connect: tiap percobaan bisa memakan beberapa detik verifikasi
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AdbEndpoint? _lastWifi;   // hanya di memori: endpoint yang baru kita putus, agar Connect berikutnya tidak meminta pengguna mengisi ulang

    public DeviceConnectionService(IAdbClient client, IDeviceMonitor monitor, IWifiConnectionService wifi, ILogger<DeviceConnectionService> logger)
    {
        _client = client;
        _monitor = monitor;
        _wifi = wifi;
        _logger = logger;
    }

    public async Task<DeviceConnectionResult> DisconnectAsync(string serial, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return Busy();
        try
        {
            var target = _monitor.Current.Devices.FirstOrDefault(d => d.Device.Serial == serial);
            if (target is null)
            {
                // Sudah hilang (USB dicabut, atau diputus dari ponsel) sebelum tombol diproses: tujuan akhir sudah tercapai.
                await TryRefreshAsync(ct).ConfigureAwait(false);
                return new DeviceConnectionResult(true, DeviceConnectionOutcome.AlreadyDisconnected, "Perangkat sudah terputus.");
            }

            if (target.Device.IsWireless && AdbEndpoint.TryParse(serial, out var endpoint))
            {
                try { await _client.DisconnectAsync(endpoint, ct).ConfigureAwait(false); }
                catch (AdbException ex)
                {
                    _logger.LogWarning("Memutus koneksi Wi-Fi gagal: {Kind}.", ex.Kind);
                    // Perangkat bisa hilang di tengah operasi (Wi-Fi mati, ponsel memutus sendiri): bila sudah tidak terdaftar, tujuan tercapai.
                    await TryRefreshAsync(ct).ConfigureAwait(false);
                    if (!_monitor.Current.Devices.Any(d => d.Device.Serial == serial))
                        return new DeviceConnectionResult(true, DeviceConnectionOutcome.AlreadyDisconnected, "Perangkat sudah terputus.");
                    return new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, ex.Message);
                }
                _lastWifi = endpoint;
            }
            else
            {
                // USB, atau Wi-Fi hasil mDNS (tidak bisa diputus dengan ip:port): lepas dari IDCam saja. Tidak ada perintah adb dan tidak ada konfigurasi yang diubah.
                _monitor.Detach(serial);
            }

            await TryRefreshAsync(ct).ConfigureAwait(false);
            var stillThere = _monitor.Current.Devices.Any(d => d.Device.Serial == serial && d.Device.State == DeviceState.Device);
            if (stillThere)
                return new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, "Perangkat belum terputus. Coba lagi.");

            var message = target.Device.IsWireless && _lastWifi is not null
                ? "Koneksi Wi-Fi diputus. Pairing tetap tersimpan."
                : "Perangkat dilepas dari IDCam. Kabel USB tidak perlu dicabut.";
            return new DeviceConnectionResult(true, DeviceConnectionOutcome.Disconnected, message);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeviceConnectionResult> ConnectAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return Busy();
        try
        {
            _monitor.ClearDetached();
            AdbStatus adb;
            try { adb = await _monitor.RefreshAsync(ct).ConfigureAwait(false); }
            catch (AdbException ex)
            {
                _logger.LogWarning("Polling adb gagal saat Connect: {Kind}.", ex.Kind);
                return new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, ex.Message);
            }
            if (adb == AdbStatus.NotFound)
                return new DeviceConnectionResult(false, DeviceConnectionOutcome.NotAvailable, "adb tidak ditemukan.");

            // Perangkat yang sudah terdaftar (USB dilepas lalu dimunculkan lagi, atau tersambung sendiri): sukses hanya bila adb melaporkannya "device".
            var snapshot = _monitor.Current;
            if (snapshot.Active is { Device.State: DeviceState.Device })
                return new DeviceConnectionResult(true, DeviceConnectionOutcome.Connected, "Perangkat tersambung.");
            if (snapshot.Active is { } waiting)
                return new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, waiting.Readiness switch
                {
                    StreamReadiness.NotAuthorized => "Menunggu izin di ponsel. Setujui dialog debugging di layar ponsel.",
                    StreamReadiness.Offline => "Ponsel offline. Cabut lalu colok kembali kabel, atau matikan dan nyalakan lagi USB debugging.",
                    _ => "Perangkat belum siap dipakai."
                });

            // Tidak ada perangkat: coba Wi-Fi tanpa meminta pengguna mengisi ulang. Endpoint terakhir dulu, lalu SEMUA yang terlihat lewat mDNS (bukan hanya yang
            // pertama): gagal di satu endpoint tidak menghentikan percobaan berikutnya. Hanya endpoint yang dicoba yang disentuh; pairing dan perangkat lain tidak.
            var candidates = await CollectWifiCandidatesAsync(ct).ConfigureAwait(false);
            if (candidates.Count == 0)
                return new DeviceConnectionResult(false, DeviceConnectionOutcome.NotAvailable,
                    "Tidak ada ponsel yang tersedia. Colok kabel USB dengan USB debugging aktif, atau aktifkan Debugging nirkabel (buka Pengaturan).");

            DeviceConnectionResult? firstFailure = null;
            foreach (var endpoint in candidates)
            {
                ct.ThrowIfCancellationRequested();
                WifiResult result;
                try { result = await _wifi.ConnectAsync(endpoint, progress: null, ct).ConfigureAwait(false); }
                catch (AdbException ex)
                {
                    _logger.LogInformation("Percobaan Wi-Fi gagal: {Kind}.", ex.Kind);
                    firstFailure ??= new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, ex.Message);
                    continue;
                }
                if (result.Success)
                {
                    _lastWifi = endpoint;
                    return new DeviceConnectionResult(true, DeviceConnectionOutcome.Connected, result.Message);
                }
                firstFailure ??= new DeviceConnectionResult(false, DeviceConnectionOutcome.Failed, result.Message);   // pesan kandidat berprioritas tertinggi
            }
            return firstFailure!;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Endpoint terakhir yang dikenal lebih dulu, lalu hasil mDNS (urut alamat lalu port, tanpa duplikat), dibatasi <see cref="MaxWifiCandidates"/>.</summary>
    private async Task<IReadOnlyList<AdbEndpoint>> CollectWifiCandidatesAsync(CancellationToken ct)
    {
        var list = new List<AdbEndpoint>();
        if (_lastWifi is { } last) list.Add(last);
        try
        {
            var found = await _client.DiscoverConnectEndpointsAsync(ct).ConfigureAwait(false);
            foreach (var e in found.OrderBy(e => e.Address.ToString(), StringComparer.Ordinal).ThenBy(e => e.Port))
                if (!list.Contains(e)) list.Add(e);
        }
        catch (AdbException ex)
        {
            _logger.LogInformation("Pencarian mDNS tidak tersedia: {Kind}.", ex.Kind);
        }
        return list.Take(MaxWifiCandidates).ToList();
    }

    private async Task TryRefreshAsync(CancellationToken ct)
    {
        try { await _monitor.RefreshAsync(ct).ConfigureAwait(false); }
        catch (AdbException ex) { _logger.LogDebug("Polling setelah operasi gagal: {Kind}.", ex.Kind); }
    }

    private static DeviceConnectionResult Busy()
        => new(false, DeviceConnectionOutcome.Busy, "Operasi koneksi sedang berjalan.");
}
