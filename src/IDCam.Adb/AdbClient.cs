using System.ComponentModel;
using System.Globalization;
using IDCam.Adb.Process;
using Microsoft.Extensions.Logging;

namespace IDCam.Adb;

public sealed class AdbClient : IAdbClient
{
    private static readonly TimeSpan QuickTimeout = TimeSpan.FromSeconds(8);   // devices dan versi; devices bisa menyalakan server
    private static readonly TimeSpan PropsTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(20);

    private readonly IProcessRunner _runner;
    private readonly IAdbLocator _locator;
    private readonly ILogger<AdbClient> _logger;
    private string? _adbPath;

    public AdbClient(IProcessRunner runner, IAdbLocator locator, ILogger<AdbClient> logger)
    {
        _runner = runner;
        _locator = locator;
        _logger = logger;
    }

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "version" }, QuickTimeout, null, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, "adb version");
        var first = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first ?? "adb";
    }

    public async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "devices", "-l" }, QuickTimeout, null, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, "adb devices");
        return AdbDevicesParser.Parse(result.StdOut);
    }

    public async Task<DeviceProps> GetPropsAsync(string serial, CancellationToken cancellationToken = default)
    {
        if (!AdbInput.IsValidSerial(serial))
            throw new AdbException(AdbErrorKind.InvalidInput, "Serial perangkat tidak valid.");

        const string script = "getprop ro.product.manufacturer; getprop ro.product.model; getprop ro.build.version.release; getprop ro.build.version.sdk; getprop ro.serialno";
        var result = await RunAsync(new[] { "-s", serial, "shell", script }, PropsTimeout, null, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, "adb shell getprop");

        var lines = result.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 4 || !int.TryParse(lines[3], NumberStyles.None, CultureInfo.InvariantCulture, out var api) || api <= 0)
            throw new AdbException(AdbErrorKind.CommandFailed, "Properti ponsel tidak dapat dibaca.");

        var hardwareSerial = lines.Length >= 5 && AdbInput.IsValidSerial(lines[4]) ? lines[4] : null;
        return new DeviceProps(lines[0], lines[1], lines[2], api, hardwareSerial);
    }

    public async Task PairAsync(AdbEndpoint endpoint, string pairingCode, CancellationToken cancellationToken = default)
    {
        if (!AdbInput.IsValidPairingCode(pairingCode))
            throw new AdbException(AdbErrorKind.InvalidInput, "Kode pairing harus 6 digit angka.");

        // Kode lewat stdin: tidak muncul di argumen proses dan tidak dicatat.
        var result = await RunAsync(new[] { "pair", endpoint.ToString() }, PairTimeout, pairingCode, cancellationToken).ConfigureAwait(false);
        var text = (result.StdOut + "\n" + result.StdErr);

        if (text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)) return;

        var reason = text.Contains("wrong password", StringComparison.OrdinalIgnoreCase)
            ? "Kode pairing salah atau sudah kedaluwarsa."
            : "Pairing gagal. Pastikan alamat, port pairing, dan kode sesuai dengan layar \"Pasangkan dengan kode\" di ponsel.";
        throw new AdbException(AdbErrorKind.CommandFailed, reason);
    }

    public async Task ConnectAsync(AdbEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        // adb connect mengembalikan exit code 0 walau gagal, jadi keluaran yang dinilai.
        var result = await RunAsync(new[] { "connect", endpoint.ToString() }, ConnectTimeout, null, cancellationToken).ConfigureAwait(false);
        var text = result.StdOut + "\n" + result.StdErr;
        if (text.Contains("connected to", StringComparison.OrdinalIgnoreCase)) return;
        throw new AdbException(AdbErrorKind.CommandFailed,
            "Tidak dapat tersambung. Pastikan Debugging nirkabel aktif di HP, HP dan PC satu jaringan, dan port sesuai layar Debugging nirkabel.");
    }

    public async Task DisconnectAsync(AdbEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "disconnect", endpoint.ToString() }, QuickTimeout, null, cancellationToken).ConfigureAwait(false);
        // "disconnected ..." atau "error: no such device" keduanya berarti tujuan akhir (tidak tersambung) tercapai.
        if (result.TimedOut) throw new AdbException(AdbErrorKind.Timeout, "adb tidak merespons saat memutus koneksi.");
    }

    public async Task<IReadOnlyList<AdbEndpoint>> DiscoverConnectEndpointsAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "mdns", "services" }, QuickTimeout, null, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, "adb mdns services");
        return AdbWifiParsers.ParseMdnsConnectEndpoints(result.StdOut);
    }

    private async Task<ProcessResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, string? stdin, CancellationToken ct)
    {
        var path = ResolvePath();
        try
        {
            var result = await _runner.RunAsync(path, args, timeout, stdin, ct).ConfigureAwait(false);
            if (result.TimedOut)
            {
                _logger.LogWarning("adb {Command} melewati batas waktu {Seconds} detik.", args[0], (int)timeout.TotalSeconds);
                throw new AdbException(AdbErrorKind.Timeout, "adb tidak merespons tepat waktu.");
            }
            return result;
        }
        catch (Win32Exception ex)
        {
            _adbPath = null; // file mungkin dihapus/dipindah; cari ulang pada pemanggilan berikutnya
            throw new AdbException(AdbErrorKind.NotFound, "adb tidak dapat dijalankan.", ex);
        }
    }

    private string ResolvePath()
    {
        _adbPath ??= _locator.Locate();
        return _adbPath ?? throw new AdbException(AdbErrorKind.NotFound, "adb tidak ditemukan.");
    }

    private void EnsureSuccess(ProcessResult result, string what)
    {
        if (result.ExitCode == 0) return;
        _logger.LogWarning("{Command} gagal dengan kode keluar {ExitCode}.", what, result.ExitCode);
        throw new AdbException(AdbErrorKind.CommandFailed, $"{what} gagal (kode {result.ExitCode}).");
    }
}
