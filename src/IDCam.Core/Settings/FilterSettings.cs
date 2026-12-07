namespace IDCam.Core.Settings;

/// <summary>
/// Penyesuaian gambar untuk preview. Nilai default (semua netral) berarti gambar asli tanpa pemrosesan.
/// Rentang: Brightness -100..100, Contrast 0..200 (%), Saturation 0..200 (%), Temperature -100..100,
/// Sharpness 0..100 (%), Gamma 0,5..2,0.
/// </summary>
public sealed record FilterSettings
{
    public const int BrightnessMin = -100, BrightnessMax = 100, BrightnessDefault = 0;
    public const int ContrastMin = 0, ContrastMax = 200, ContrastDefault = 100;
    public const int SaturationMin = 0, SaturationMax = 200, SaturationDefault = 100;
    public const int TemperatureMin = -100, TemperatureMax = 100, TemperatureDefault = 0;
    public const int SharpnessMin = 0, SharpnessMax = 100, SharpnessDefault = 0;
    public const double GammaMin = 0.5, GammaMax = 2.0, GammaDefault = 1.0;

    public int Brightness { get; init; } = BrightnessDefault;
    public int Contrast { get; init; } = ContrastDefault;
    public int Saturation { get; init; } = SaturationDefault;
    public int Temperature { get; init; } = TemperatureDefault;
    public int Sharpness { get; init; } = SharpnessDefault;
    public double Gamma { get; init; } = GammaDefault;

    public static FilterSettings Default { get; } = new();

    /// <summary>True bila semua parameter netral: gambar keluaran identik dengan gambar sumber.</summary>
    public bool IsDefault => Brightness == BrightnessDefault && Contrast == ContrastDefault && Saturation == SaturationDefault
                             && Temperature == TemperatureDefault && Sharpness == SharpnessDefault && Gamma == GammaDefault;

    /// <summary>Hanya Sharpness yang membutuhkan tetangga piksel; sisanya per piksel.</summary>
    public bool HasColorAdjustment => Brightness != BrightnessDefault || Contrast != ContrastDefault || Saturation != SaturationDefault
                                      || Temperature != TemperatureDefault || Gamma != GammaDefault;

    public bool IsValid => Brightness is >= BrightnessMin and <= BrightnessMax
                           && Contrast is >= ContrastMin and <= ContrastMax
                           && Saturation is >= SaturationMin and <= SaturationMax
                           && Temperature is >= TemperatureMin and <= TemperatureMax
                           && Sharpness is >= SharpnessMin and <= SharpnessMax
                           && !double.IsNaN(Gamma) && Gamma is >= GammaMin and <= GammaMax;

    /// <summary>Menjepit setiap parameter ke rentangnya (untuk masukan UI). Gamma NaN menjadi default.</summary>
    public FilterSettings Clamped() => new()
    {
        Brightness = Math.Clamp(Brightness, BrightnessMin, BrightnessMax),
        Contrast = Math.Clamp(Contrast, ContrastMin, ContrastMax),
        Saturation = Math.Clamp(Saturation, SaturationMin, SaturationMax),
        Temperature = Math.Clamp(Temperature, TemperatureMin, TemperatureMax),
        Sharpness = Math.Clamp(Sharpness, SharpnessMin, SharpnessMax),
        Gamma = double.IsNaN(Gamma) ? GammaDefault : Math.Clamp(Gamma, GammaMin, GammaMax)
    };
}
