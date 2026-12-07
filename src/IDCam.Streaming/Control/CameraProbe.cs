using System.Collections.Concurrent;
using IDCam.Core.Imaging;
using IDCam.Core.Settings;
using IDCam.Streaming.Device;
using Microsoft.Extensions.Logging;

namespace IDCam.Streaming.Control;

public interface ICameraProbe
{
    /// <summary>Kemampuan kamera yang akan dipakai sesi (arah depan/belakang). Dijalankan setelah sesi berjalan; berkas server sudah ada di ponsel.</summary>
    Task<CameraCapabilities> ProbeAsync(string serial, CameraFacing facing, CancellationToken cancellationToken);
}

/// <summary>
/// Memeriksa kamera ponsel tanpa membuka kamera: daftar kamera + zoom-range dari server scrcpy (<c>list_cameras</c>), dan info flash dari dumpsys.
/// Hasil per perangkat disimpan karena kamera fisik tidak berubah; pemeriksaan yang gagal tidak disimpan.
/// </summary>
public sealed class CameraProbe : ICameraProbe
{
    private sealed record DeviceData(IReadOnlyList<CameraInfo> Cameras, IReadOnlyDictionary<string, bool> Flash, bool? FlashFeature);

    private readonly IStreamAdb _adb;
    private readonly ILogger<CameraProbe> _logger;
    private readonly ConcurrentDictionary<string, DeviceData> _cache = new(StringComparer.Ordinal);

    public CameraProbe(IStreamAdb adb, ILogger<CameraProbe> logger)
    {
        _adb = adb;
        _logger = logger;
    }

    public async Task<CameraCapabilities> ProbeAsync(string serial, CameraFacing facing, CancellationToken cancellationToken)
    {
        if (!_cache.TryGetValue(serial, out var data))
        {
            data = await LoadAsync(serial, cancellationToken).ConfigureAwait(false);
            _cache[serial] = data;
        }

        var wanted = facing == CameraFacing.Front ? "front" : "back";
        var camera = data.Cameras.FirstOrDefault(c => c.Facing == wanted);
        if (camera is null)
        {
            _logger.LogWarning("Kamera {Facing} tidak ditemukan pada daftar kamera ponsel.", wanted);
            return CameraCapabilities.Unavailable;
        }

        TorchSupport torch;
        if (data.Flash.TryGetValue(camera.Id, out var hasFlash))
            torch = hasFlash ? TorchSupport.Supported : TorchSupport.Unsupported;
        else if (data.FlashFeature == true && facing == CameraFacing.Back)
        {
            _logger.LogInformation("Info flash per kamera tidak terbaca; memakai fitur perangkat android.hardware.camera.flash untuk kamera belakang.");
            torch = TorchSupport.Supported;
        }
        else
            torch = TorchSupport.Unsupported;

        _logger.LogInformation("Kamera {Id} ({Facing}): senter={Torch}, zoom maksimum={Zoom}.", camera.Id, wanted, torch, camera.ZoomMax);
        return new CameraCapabilities(camera.Id, torch, camera.ZoomMax ?? 1.0);
    }

    private async Task<DeviceData> LoadAsync(string serial, CancellationToken ct)
    {
        var cameras = CameraListParser.Parse(await _adb.ListCamerasAsync(serial, ct).ConfigureAwait(false));

        IReadOnlyDictionary<string, bool> flash = new Dictionary<string, bool>();
        try { flash = CameraFlashParser.Parse(await _adb.DumpCameraServiceAsync(serial, ct).ConfigureAwait(false)); }
        catch (StreamingException ex) { _logger.LogDebug(ex, "dumpsys media.camera tidak dapat dibaca."); }

        bool? feature = null;
        if (flash.Count == 0)
        {
            try { feature = CameraFlashParser.HasFlashFeature(await _adb.ListFeaturesAsync(serial, ct).ConfigureAwait(false)); }
            catch (StreamingException ex) { _logger.LogDebug(ex, "pm list features tidak dapat dibaca."); }
        }
        return new DeviceData(cameras, flash, feature);
    }
}
