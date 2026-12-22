using System.Globalization;
using IDCam.Adb;
using IDCam.Adb.Process;
using IDCam.Streaming.H264;
using Microsoft.Extensions.Logging;

namespace IDCam.Streaming.Device;

/// <summary>Operasi adb yang dibutuhkan streaming. Terpisah dari <see cref="IAdbClient"/> (yang hanya untuk koneksi) agar tidak mengubah kontraknya.</summary>
public interface IStreamAdb
{
    Task PushServerAsync(string serial, string localPath, CancellationToken cancellationToken);

    /// <summary>Membuat <c>adb forward tcp:0 localabstract:NAMA</c> dan mengembalikan port lokal yang dipilih adb.</summary>
    Task<int> ForwardAsync(string serial, string socketName, CancellationToken cancellationToken);

    Task RemoveForwardAsync(string serial, int port);

    /// <summary>Menjalankan server scrcpy di ponsel. Proses adb hidup selama server hidup.</summary>
    IRunningProcess StartServer(string serial, IReadOnlyList<string> serverArguments);

    /// <summary>Hapus berkas server dari ponsel (upaya terbaik; kegagalan tidak dilempar).</summary>
    Task RemoveServerFileAsync(string serial);

    /// <summary>Menjalankan server scrcpy sekali dengan <c>list_cameras=true</c> (hanya membaca daftar kamera, tidak membuka kamera). Berkas server harus sudah ada di ponsel.</summary>
    Task<string> ListCamerasAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Keluaran <c>dumpsys media.camera</c>: sumber info flash per kamera.</summary>
    Task<string> DumpCameraServiceAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Keluaran <c>pm list features</c>: cadangan bila dumpsys tidak bisa dibaca.</summary>
    Task<string> ListFeaturesAsync(string serial, CancellationToken cancellationToken);
    Task<VideoDimensions?> GetDisplaySizeAsync(string serial, CancellationToken cancellationToken);
}

public sealed class StreamAdb : IStreamAdb
{
    private static readonly TimeSpan PushTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuickTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);

    private readonly IAdbLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly IProcessHost _host;
    private readonly ILogger<StreamAdb> _logger;

    public StreamAdb(IAdbLocator locator, IProcessRunner runner, IProcessHost host, ILogger<StreamAdb> logger)
    {
        _locator = locator;
        _runner = runner;
        _host = host;
        _logger = logger;
    }

    public async Task PushServerAsync(string serial, string localPath, CancellationToken cancellationToken)
    {
        var result = await RunAsync(new[] { "-s", ValidSerial(serial), "push", localPath, ScrcpyConstants.DeviceJarPath }, PushTimeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger.LogWarning("adb push gagal (kode {ExitCode}).", result.ExitCode);
            throw new StreamingException(StreamFailure.AdbUnavailable, "Tidak dapat mengirim server kamera ke ponsel. Pastikan ponsel masih terhubung dan layarnya tidak terkunci.");
        }
    }

    public async Task<int> ForwardAsync(string serial, string socketName, CancellationToken cancellationToken)
    {
        var result = await RunAsync(new[] { "-s", ValidSerial(serial), "forward", "tcp:0", "localabstract:" + socketName }, QuickTimeout, cancellationToken).ConfigureAwait(false);
        var text = result.StdOut.Trim();
        if (result.ExitCode != 0 || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            _logger.LogWarning("adb forward gagal (kode {ExitCode}).", result.ExitCode);
            throw new StreamingException(StreamFailure.AdbUnavailable, "Tidak dapat membuka jalur data ke ponsel (adb forward).");
        }
        return port;
    }

    public async Task RemoveForwardAsync(string serial, int port)
    {
        try { await RunAsync(new[] { "-s", ValidSerial(serial), "forward", "--remove", "tcp:" + port.ToString(CultureInfo.InvariantCulture) }, QuickTimeout, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is StreamingException or AdbException) { _logger.LogDebug(ex, "Gagal menghapus adb forward."); }
    }

    public IRunningProcess StartServer(string serial, IReadOnlyList<string> serverArguments)
    {
        var adb = _locator.Locate() ?? throw new StreamingException(StreamFailure.AdbUnavailable, "adb tidak ditemukan.");
        // adb shell menggabungkan argumen dengan spasi untuk shell ponsel. Semua nilai dibangun IDCam dan tidak memuat spasi atau karakter khusus.
        var args = new List<string>
        {
            "-s", ValidSerial(serial), "shell",
            "CLASSPATH=" + ScrcpyConstants.DeviceJarPath,
            "app_process", "/", ScrcpyConstants.ServerMainClass, ScrcpyConstants.Version
        };
        args.AddRange(serverArguments);
        return _host.Start(adb, args);
    }

    public async Task RemoveServerFileAsync(string serial)
    {
        try { await RunAsync(new[] { "-s", ValidSerial(serial), "shell", "rm", "-f", ScrcpyConstants.DeviceJarPath }, QuickTimeout, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is StreamingException or AdbException) { _logger.LogDebug(ex, "Gagal menghapus server dari ponsel."); }
    }

    public async Task<string> ListCamerasAsync(string serial, CancellationToken cancellationToken)
    {
        var args = new List<string>
        {
            "-s", ValidSerial(serial), "shell",
            "CLASSPATH=" + ScrcpyConstants.DeviceJarPath,
            "app_process", "/", ScrcpyConstants.ServerMainClass, ScrcpyConstants.Version,
            "list_cameras=true", "cleanup=false", "log_level=info"
        };
        var result = await RunAsync(args, ListTimeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new StreamingException(StreamFailure.ControlFailed, "Daftar kamera ponsel tidak dapat dibaca.");
        return result.StdOut + "\n" + result.StdErr;
    }

    public Task<string> DumpCameraServiceAsync(string serial, CancellationToken cancellationToken)
        => ShellTextAsync(serial, new[] { "dumpsys", "media.camera" }, cancellationToken);

    public Task<string> ListFeaturesAsync(string serial, CancellationToken cancellationToken)
        => ShellTextAsync(serial, new[] { "pm", "list", "features" }, cancellationToken);

    public async Task<VideoDimensions?> GetDisplaySizeAsync(string serial, CancellationToken cancellationToken)
        => AndroidDisplaySize.Parse(await ShellTextAsync(serial, new[] { "wm", "size" }, cancellationToken).ConfigureAwait(false));

    private async Task<string> ShellTextAsync(string serial, string[] command, CancellationToken ct)
    {
        var args = new List<string> { "-s", ValidSerial(serial), "shell" };
        args.AddRange(command);
        var result = await RunAsync(args, ListTimeout, ct).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new StreamingException(StreamFailure.ControlFailed, "Informasi kamera ponsel tidak dapat dibaca.");
        return result.StdOut;
    }

    private static string ValidSerial(string serial)
        => AdbInput.IsValidSerial(serial) ? serial : throw new StreamingException(StreamFailure.InvalidRequest, "Serial perangkat tidak valid.");

    private async Task<ProcessResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var adb = _locator.Locate() ?? throw new StreamingException(StreamFailure.AdbUnavailable, "adb tidak ditemukan.");
        try
        {
            var result = await _runner.RunAsync(adb, args, timeout, null, ct).ConfigureAwait(false);
            if (result.TimedOut) throw new StreamingException(StreamFailure.AdbUnavailable, "adb tidak merespons tepat waktu.");
            return result;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new StreamingException(StreamFailure.AdbUnavailable, "adb tidak dapat dijalankan.", ex);
        }
    }
}
