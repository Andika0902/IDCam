using Microsoft.Extensions.Logging;

namespace IDCam.Adb;

public enum WifiStage { Pairing, DiscoveringPort, Connecting, Verifying }

public enum WifiStageStatus { Running, Succeeded, Failed }

/// <summary>Laporan tahap koneksi. Pesan tidak pernah memuat kode pairing.</summary>
public sealed record WifiProgress(WifiStage Stage, WifiStageStatus Status, string Message);

public sealed record WifiResult(bool Success, string Message, AdbEndpoint? Endpoint = null, bool NeedsManualPort = false);

/// <summary>
/// Koneksi Wi-Fi memakai Android Wireless Debugging (Android 11+): adb pair, penemuan port koneksi lewat mDNS, adb connect, verifikasi.
/// ADB TCP/IP klasik (adb tcpip, port 5555) tidak dipakai sebagai metode koneksi.
/// </summary>
public interface IWifiConnectionService
{
    /// <summary>adb pair dengan kode, cari port koneksi lewat mDNS pada IP yang sama, adb connect, verifikasi.</summary>
    Task<WifiResult> PairAndConnectAsync(AdbEndpoint pairEndpoint, string pairingCode, IProgress<WifiProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Menyambung ke endpoint koneksi yang diketahui, lalu verifikasi muncul berstatus "device".</summary>
    Task<WifiResult> ConnectAsync(AdbEndpoint endpoint, IProgress<WifiProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Memutus seluruh koneksi Wi-Fi (ip:port). Koneksi USB tidak disentuh.</summary>
    Task<WifiResult> DisconnectAsync(IProgress<WifiProgress>? progress, CancellationToken cancellationToken);
}

public sealed class WifiConnectionService : IWifiConnectionService
{
    private const int VerifyAttempts = 16;             // 16 x 500 ms = 8 detik

    private readonly IAdbClient _client;
    private readonly IDeviceMonitor _monitor;
    private readonly ILogger<WifiConnectionService> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public WifiConnectionService(IAdbClient client, IDeviceMonitor monitor, ILogger<WifiConnectionService> logger)
        : this(client, monitor, logger, Task.Delay) { }

    internal WifiConnectionService(IAdbClient client, IDeviceMonitor monitor, ILogger<WifiConnectionService> logger, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _client = client;
        _monitor = monitor;
        _logger = logger;
        _delay = delay;
    }

    public async Task<WifiResult> PairAndConnectAsync(AdbEndpoint pairEndpoint, string pairingCode, IProgress<WifiProgress>? progress, CancellationToken ct)
    {
        Report(progress, WifiStage.Pairing, WifiStageStatus.Running, "Memasangkan dengan HP…");
        try
        {
            await _client.PairAsync(pairEndpoint, pairingCode, ct).ConfigureAwait(false);
        }
        catch (AdbException ex)
        {
            _logger.LogWarning("Pairing gagal: {Kind}.", ex.Kind);
            Report(progress, WifiStage.Pairing, WifiStageStatus.Failed, ex.Message);
            return new WifiResult(false, ex.Message);
        }
        Report(progress, WifiStage.Pairing, WifiStageStatus.Succeeded, "Pairing berhasil.");

        // Port koneksi BUKAN port pairing. Cari lewat mDNS pada IP yang sama; bila gagal, minta pengguna mengisinya.
        Report(progress, WifiStage.DiscoveringPort, WifiStageStatus.Running, "Mencari port koneksi HP…");
        AdbEndpoint? endpoint = null;
        try
        {
            var found = await _client.DiscoverConnectEndpointsAsync(ct).ConfigureAwait(false);
            endpoint = found.Where(e => e.Address.Equals(pairEndpoint.Address)).OrderBy(e => e.Port).Select(e => (AdbEndpoint?)e).FirstOrDefault();
        }
        catch (AdbException ex)
        {
            _logger.LogInformation("Pencarian mDNS tidak tersedia: {Kind}.", ex.Kind);
        }

        if (endpoint is null)
        {
            const string manual = "Pairing berhasil, tetapi port koneksi tidak ditemukan otomatis. Isi port dari layar Debugging nirkabel (bukan port pairing), lalu klik Sambungkan.";
            Report(progress, WifiStage.DiscoveringPort, WifiStageStatus.Failed, manual);
            return new WifiResult(false, manual, NeedsManualPort: true);
        }
        Report(progress, WifiStage.DiscoveringPort, WifiStageStatus.Succeeded, "Port koneksi ditemukan.");

        return await ConnectAndVerifyAsync(endpoint.Value, progress, ct).ConfigureAwait(false);
    }

    public Task<WifiResult> ConnectAsync(AdbEndpoint endpoint, IProgress<WifiProgress>? progress, CancellationToken ct)
        => ConnectAndVerifyAsync(endpoint, progress, ct);

    public async Task<WifiResult> DisconnectAsync(IProgress<WifiProgress>? progress, CancellationToken ct)
    {
        var targets = _monitor.Current.Devices
            .Where(d => d.Device.Kind == DeviceKind.Wireless)
            .Select(d => d.Device.Serial)
            .ToList();

        if (targets.Count == 0)
        {
            const string none = "Tidak ada koneksi Wi-Fi yang aktif.";
            Report(progress, WifiStage.Connecting, WifiStageStatus.Failed, none);
            return new WifiResult(false, none);
        }

        var skippedMdns = false;
        Report(progress, WifiStage.Connecting, WifiStageStatus.Running, "Memutus koneksi Wi-Fi…");
        foreach (var serial in targets)
        {
            if (!AdbEndpoint.TryParse(serial, out var endpoint)) { skippedMdns = true; continue; }
            try { await _client.DisconnectAsync(endpoint, ct).ConfigureAwait(false); }
            catch (AdbException ex)
            {
                _logger.LogWarning("Memutus koneksi gagal: {Kind}.", ex.Kind);
                Report(progress, WifiStage.Connecting, WifiStageStatus.Failed, ex.Message);
                return new WifiResult(false, ex.Message);
            }
        }
        await _monitor.RefreshAsync(ct).ConfigureAwait(false);

        var message = skippedMdns
            ? "Koneksi ip:port diputus. Koneksi hasil penemuan otomatis hanya bisa dimatikan lewat Debugging nirkabel di HP."
            : "Koneksi Wi-Fi diputus.";
        Report(progress, WifiStage.Connecting, WifiStageStatus.Succeeded, message);
        return new WifiResult(true, message);
    }

    // ---- internal ----

    private async Task<WifiResult> ConnectAndVerifyAsync(AdbEndpoint endpoint, IProgress<WifiProgress>? progress, CancellationToken ct)
    {
        Report(progress, WifiStage.Connecting, WifiStageStatus.Running, "Menyambung lewat Wi-Fi…");
        try
        {
            await _client.ConnectAsync(endpoint, ct).ConfigureAwait(false);
        }
        catch (AdbException ex)
        {
            _logger.LogWarning("adb connect gagal: {Kind}.", ex.Kind);
            Report(progress, WifiStage.Connecting, WifiStageStatus.Failed, ex.Message);
            return new WifiResult(false, ex.Message);
        }
        return await VerifyAsync(endpoint, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Sukses hanya jika perangkat ip:port benar-benar muncul berstatus "device" di adb, bukan sekadar perintah connect kembali tanpa error.</summary>
    private async Task<WifiResult> VerifyAsync(AdbEndpoint endpoint, IProgress<WifiProgress>? progress, CancellationToken ct)
    {
        Report(progress, WifiStage.Verifying, WifiStageStatus.Running, "Memverifikasi koneksi…");
        var serial = endpoint.ToString();
        var sawUnauthorized = false;

        for (var attempt = 0; attempt < VerifyAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await _monitor.RefreshAsync(ct).ConfigureAwait(false);

            var seen = _monitor.Current.Devices.FirstOrDefault(d => d.Device.Serial == serial);
            if (seen is { Device.State: DeviceState.Device })
            {
                const string ok = "Tersambung lewat Wi-Fi.";
                Report(progress, WifiStage.Verifying, WifiStageStatus.Succeeded, ok);
                return new WifiResult(true, ok, endpoint);
            }
            if (seen is { Device.State: DeviceState.Unauthorized or DeviceState.Authorizing }) sawUnauthorized = true;

            await _delay(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
        }

        var message = sawUnauthorized
            ? "HP menunggu izin. Setujui dialog debugging di layar HP, lalu klik Sambungkan lagi."
            : "Perintah sambung berhasil, tetapi perangkat belum muncul berstatus Terhubung. Coba lagi dalam beberapa detik.";
        Report(progress, WifiStage.Verifying, WifiStageStatus.Failed, message);
        return new WifiResult(false, message, endpoint);
    }

    private static void Report(IProgress<WifiProgress>? progress, WifiStage stage, WifiStageStatus status, string message)
        => progress?.Report(new WifiProgress(stage, status, message));
}
