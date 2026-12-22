namespace IDCam.Core.Settings;

public enum CameraFacing { Back, Front }

public enum ConnectionPreference { Usb, Wireless }

public enum StreamResolution { P720, P1080, P1440, P2160 }

public enum LogVerbosity { Warning, Information, Debug }

/// <summary>Mode tema antarmuka. <see cref="System"/> mengikuti preferensi tema aplikasi Windows.</summary>
public enum ThemeMode { Dark, Light, System }

/// <summary>Rasio tangkapan kamera, pratinjau, dan keluaran kamera virtual.</summary>
public enum PreviewAspect { Ratio16x9, Ratio4x3, Native, Ratio1x1 }

/// <summary>Bahasa antarmuka yang resource terjemahannya tersedia.</summary>
public enum AppLanguage { Indonesian, English }

public static class PreviewAspectExtensions
{
    /// <summary>Lebar dibagi tinggi, atau 0 untuk FULL yang mengikuti rasio layar ponsel.</summary>
    public static double ToRatio(this PreviewAspect value) => value switch
    {
        PreviewAspect.Ratio16x9 => 16.0 / 9.0,
        PreviewAspect.Ratio4x3 => 4.0 / 3.0,
        PreviewAspect.Ratio1x1 => 1.0,
        _ => 0.0
    };

    /// <summary>Ukuran keluaran FULL mengikuti rasio layar, dalam batas protokol kamera virtual.</summary>
    public static (int Width, int Height) FullSize(int targetHeight, double ratio)
    {
        if (targetHeight < 2 || !double.IsFinite(ratio) || ratio < 1 || ratio > 4)
            throw new ArgumentOutOfRangeException(nameof(ratio));
        var height = Math.Max(2, Math.Min(Math.Min(targetHeight, 2160), (int)(3840 / ratio)) & ~1);
        var width = Math.Min(3840, (int)Math.Round(height * ratio) & ~1);
        return (width, height);
    }
}

/// <summary>Pemetaan slider Skala UI (0-100 %) ke faktor skala tata letak.</summary>
public static class UiScale
{
    public const int MinPercent = 0;
    public const int MaxPercent = 100;
    public const int DefaultPercent = 50;
    public const double MinFactor = 0.80;
    public const double MaxFactor = 1.20;

    /// <summary>0 % menjadi 0,80x, 50 % menjadi 1,00x, 100 % menjadi 1,20x. Nilai di luar rentang dijepit.</summary>
    public static double ToFactor(int percent)
    {
        var p = Math.Clamp(percent, MinPercent, MaxPercent);
        return MinFactor + (MaxFactor - MinFactor) * p / (MaxPercent - MinPercent);
    }
}

public static class StreamResolutionExtensions
{
    public static (int Width, int Height) ToSize(this StreamResolution value) => value switch
    {
        StreamResolution.P720 => (1280, 720),
        StreamResolution.P1080 => (1920, 1080),
        StreamResolution.P1440 => (2560, 1440),
        StreamResolution.P2160 => (3840, 2160),
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static string ToLabel(this StreamResolution value) => value == StreamResolution.P2160 ? "4K" : $"{value.ToSize().Height}p";
}
