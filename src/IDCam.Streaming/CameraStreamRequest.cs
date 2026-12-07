using IDCam.Core.Settings;

namespace IDCam.Streaming;

/// <summary>Satu permintaan streaming kamera ke satu ponsel. Serial adalah serial adb perangkat aktif (hasil DeviceMonitor).</summary>
public sealed record CameraStreamRequest(
    string Serial,
    CameraFacing Camera,
    StreamResolution Resolution,
    int FrameRate)
{
    /// <summary>Lebar maksimum gambar preview. Gambar yang lebih lebar diperkecil oleh decoder agar UI tidak menyalin puluhan MB per frame.</summary>
    public int PreviewMaxWidth { get; init; } = 1280;
}
