namespace IDCam.Core.Settings;

public sealed record SettingsValidationResult(AppSettings Settings, IReadOnlyList<string> Issues)
{
    public bool IsClean => Issues.Count == 0;
}

public static class SettingsValidator
{
    /// <summary>Mengembalikan salinan yang aman dipakai; nilai tidak valid diganti default dan dicatat di Issues.</summary>
    public static SettingsValidationResult Validate(AppSettings? input)
    {
        var defaults = new AppSettings();
        if (input is null)
            return new SettingsValidationResult(defaults, new[] { "Pengaturan kosong; memakai default." });

        var issues = new List<string>();

        var camera = Enum.IsDefined(input.DefaultCamera) ? input.DefaultCamera : Fix(nameof(input.DefaultCamera), defaults.DefaultCamera);
        var resolution = Enum.IsDefined(input.DefaultResolution) ? input.DefaultResolution : Fix(nameof(input.DefaultResolution), defaults.DefaultResolution);
        var fps = Array.IndexOf(AppSettings.AllowedFrameRates, input.DefaultFrameRate) >= 0 ? input.DefaultFrameRate : Fix(nameof(input.DefaultFrameRate), defaults.DefaultFrameRate);
        var rotation = Array.IndexOf(AppSettings.AllowedRotations, input.Rotation) >= 0 ? input.Rotation : Fix(nameof(input.Rotation), defaults.Rotation);
        var connection = Enum.IsDefined(input.ConnectionPreference) ? input.ConnectionPreference : Fix(nameof(input.ConnectionPreference), defaults.ConnectionPreference);
        var verbosity = Enum.IsDefined(input.LogVerbosity) ? input.LogVerbosity : Fix(nameof(input.LogVerbosity), defaults.LogVerbosity);

        var theme = Enum.IsDefined(input.ThemeMode) ? input.ThemeMode : Fix(nameof(input.ThemeMode), defaults.ThemeMode);
        var aspect = Enum.IsDefined(input.PreviewAspect) ? input.PreviewAspect : Fix(nameof(input.PreviewAspect), defaults.PreviewAspect);
        var language = Enum.IsDefined(input.Language) ? input.Language : Fix(nameof(input.Language), defaults.Language);
        var overlayColor = IsHexColor(input.OverlayColor) ? input.OverlayColor.ToUpperInvariant() : Fix(nameof(input.OverlayColor), defaults.OverlayColor);
        var scale = input.UiScalePercent is >= UiScale.MinPercent and <= UiScale.MaxPercent ? input.UiScalePercent : Fix(nameof(input.UiScalePercent), defaults.UiScalePercent);


        T Fix<T>(string name, T fallback)
        {
            issues.Add($"Nilai {name} tidak valid; memakai {fallback}.");
            return fallback;
        }

        var result = new AppSettings
        {
            SchemaVersion = AppSettings.CurrentSchemaVersion,
            DefaultCamera = camera,
            DefaultResolution = resolution,
            DefaultFrameRate = fps,
            Rotation = rotation,
            MirrorImage = input.MirrorImage,
            ConnectionPreference = connection,
            LogVerbosity = verbosity,
            ShowStreamInfo = input.ShowStreamInfo,
            ShowCompositionGrid = input.ShowCompositionGrid,
            ShowConnectionIndicator = input.ShowConnectionIndicator,
            OverlayColor = overlayColor,
            ThemeMode = theme,
            PreviewAspect = aspect,
            UiScalePercent = scale,
            Language = language,
            VirtualCameraEnabled = input.VirtualCameraEnabled,
            Filters = ValidateFilters(input.Filters, issues)
        };
        return new SettingsValidationResult(result, issues);
    }

    /// <summary>Parameter di luar rentang diganti default per parameter (konsisten dengan pengaturan lain); parameter valid dipertahankan.</summary>
    private static FilterSettings ValidateFilters(FilterSettings? input, List<string> issues)
    {
        if (input is null)
        {
            issues.Add("Nilai Filters kosong; memakai default.");
            return new FilterSettings();
        }

        int Pick(string name, int value, int min, int max, int fallback)
        {
            if (value >= min && value <= max) return value;
            issues.Add($"Nilai Filters.{name} tidak valid; memakai {fallback}.");
            return fallback;
        }

        var gamma = input.Gamma;
        if (double.IsNaN(gamma) || gamma < FilterSettings.GammaMin || gamma > FilterSettings.GammaMax)
        {
            issues.Add($"Nilai Filters.Gamma tidak valid; memakai {FilterSettings.GammaDefault.ToString(System.Globalization.CultureInfo.InvariantCulture)}.");
            gamma = FilterSettings.GammaDefault;
        }

        return new FilterSettings
        {
            Brightness = Pick(nameof(input.Brightness), input.Brightness, FilterSettings.BrightnessMin, FilterSettings.BrightnessMax, FilterSettings.BrightnessDefault),
            Contrast = Pick(nameof(input.Contrast), input.Contrast, FilterSettings.ContrastMin, FilterSettings.ContrastMax, FilterSettings.ContrastDefault),
            Saturation = Pick(nameof(input.Saturation), input.Saturation, FilterSettings.SaturationMin, FilterSettings.SaturationMax, FilterSettings.SaturationDefault),
            Temperature = Pick(nameof(input.Temperature), input.Temperature, FilterSettings.TemperatureMin, FilterSettings.TemperatureMax, FilterSettings.TemperatureDefault),
            Sharpness = Pick(nameof(input.Sharpness), input.Sharpness, FilterSettings.SharpnessMin, FilterSettings.SharpnessMax, FilterSettings.SharpnessDefault),
            Gamma = gamma
        };
    }

    private static bool IsHexColor(string? value)
        => value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
}
