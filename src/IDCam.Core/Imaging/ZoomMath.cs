namespace IDCam.Core.Imaging;

/// <summary>
/// Perhitungan zoom. Zoom native kamera Android (scrcpy) hanya bergerak per langkah: tiap perintah zoom-in/zoom-out
/// mengalikan atau membagi rasio dengan <see cref="NativeStep"/> (1 + 1/16). Tingkat ke-n = NativeStep^n.
/// Zoom digital (crop + scaling di PC) kontinu sampai <see cref="DigitalMax"/>.
/// </summary>
public static class ZoomMath
{
    public const double Min = 1.0;
    public const double NativeStep = 1.0 + 1.0 / 16.0;
    public const double DigitalMax = 4.0;

    /// <summary>Tingkat native tertinggi yang tidak melewati batas kamera. 0 bila kamera tidak bisa zoom melebihi 1,0x.</summary>
    public static int MaxNativeIndex(double cameraMaxRatio)
    {
        if (double.IsNaN(cameraMaxRatio) || cameraMaxRatio <= Min) return 0;
        return (int)Math.Floor(Math.Log(cameraMaxRatio) / Math.Log(NativeStep) + 1e-9);
    }

    /// <summary>Rasio zoom pada tingkat native <paramref name="index"/> (dijepit ke 0 atau lebih).</summary>
    public static double NativeRatio(int index) => Math.Pow(NativeStep, Math.Max(0, index));

    /// <summary>Tingkat native terdekat untuk sebuah rasio, dijepit ke 0..<paramref name="maxIndex"/>.</summary>
    public static int NativeIndex(double ratio, int maxIndex)
    {
        if (double.IsNaN(ratio) || ratio <= Min) return 0;
        var index = (int)Math.Round(Math.Log(ratio) / Math.Log(NativeStep));
        return Math.Clamp(index, 0, Math.Max(0, maxIndex));
    }

    /// <summary>Rasio maksimum yang benar-benar dapat dicapai lewat langkah native.</summary>
    public static double NativeMaxReachable(double cameraMaxRatio) => NativeRatio(MaxNativeIndex(cameraMaxRatio));

    public static double ClampDigital(double ratio) => double.IsNaN(ratio) ? Min : Math.Clamp(ratio, Min, DigitalMax);
}
