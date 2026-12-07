namespace IDCam.Streaming.Control;

public enum TorchSupport { Unknown, Supported, Unsupported }

/// <summary>
/// Keadaan kontrol kamera pada sesi aktif. Semua nilai adalah yang sudah dikonfirmasi ponsel (lewat log server), bukan yang diminta UI.
/// <see cref="Ready"/> false = sesi belum berjalan atau kemampuan kamera masih diperiksa.
/// </summary>
public sealed record CameraControlState(bool Ready, TorchSupport Torch, bool TorchOn, double NativeZoomMax, double NativeZoom)
{
    public static readonly CameraControlState None = new(false, TorchSupport.Unknown, false, 1.0, 1.0);

    /// <summary>Zoom bawaan kamera tersedia bila rasio maksimum yang bisa dicapai lebih dari 1,0x.</summary>
    public bool NativeZoomAvailable => NativeZoomMax > 1.0 + 1e-6;
}

/// <summary>Hasil pemeriksaan kamera yang dipakai sesi (kamera pertama dengan arah depan/belakang yang diminta, seperti pemilihan server scrcpy).</summary>
public sealed record CameraCapabilities(string? CameraId, TorchSupport Torch, double CameraZoomMax)
{
    /// <summary>Pemeriksaan gagal: tanpa senter dan tanpa zoom bawaan (zoom digital tetap bisa).</summary>
    public static readonly CameraCapabilities Unavailable = new(null, TorchSupport.Unsupported, 1.0);
}

public sealed record CameraInfo(string Id, string Facing, double? ZoomMax);

/// <summary>Byte pesan kontrol scrcpy v5.0.1 (ControlMessage.java: TYPE_CAMERA_SET_TORCH=18, ZOOM_IN=19, ZOOM_OUT=20).</summary>
public static class CameraControlMessages
{
    public const byte TypeSetTorch = 18;
    public const byte TypeZoomIn = 19;
    public const byte TypeZoomOut = 20;

    public static byte[] SetTorch(bool on) => new[] { TypeSetTorch, (byte)(on ? 1 : 0) };

    public static byte[] Zoom(bool zoomIn, int steps)
    {
        var bytes = new byte[Math.Max(0, steps)];
        Array.Fill(bytes, zoomIn ? TypeZoomIn : TypeZoomOut);
        return bytes;
    }
}
