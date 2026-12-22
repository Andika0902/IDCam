using IDCam.Core.Settings;
using Xunit;

namespace IDCam.Core.Tests;

public class SettingsValidatorTests
{
    [Fact]
    public void Null_input_returns_defaults_with_issue()
    {
        var result = SettingsValidator.Validate(null);
        Assert.Equal(new AppSettings(), result.Settings);
        Assert.False(result.IsClean);
    }

    [Fact]
    public void Valid_settings_are_unchanged()
    {
        var input = new AppSettings
        {
            DefaultCamera = CameraFacing.Front,
            DefaultResolution = StreamResolution.P720,
            DefaultFrameRate = 60,
            Rotation = 90,
            MirrorImage = true,
            ConnectionPreference = ConnectionPreference.Wireless,
            LogVerbosity = LogVerbosity.Debug,
            ShowStreamInfo = false,
            ShowCompositionGrid = true
        };
        var result = SettingsValidator.Validate(input);
        Assert.True(result.IsClean);
        Assert.Equal(input, result.Settings);
    }

    [Fact]
    public void Display_overlay_defaults_are_info_on_and_grid_off()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.ShowStreamInfo);
        Assert.False(defaults.ShowCompositionGrid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    [InlineData(-30)]
    public void Unsupported_frame_rate_falls_back_to_default(int fps)
    {
        var result = SettingsValidator.Validate(new AppSettings { DefaultFrameRate = fps });
        Assert.Equal(60, result.Settings.DefaultFrameRate);
        Assert.Single(result.Issues);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    [InlineData(60)]
    public void Supported_frame_rates_are_preserved(int fps)
    {
        var result = SettingsValidator.Validate(new AppSettings { DefaultFrameRate = fps });
        Assert.Equal(fps, result.Settings.DefaultFrameRate);
        Assert.True(result.IsClean);
    }

    [Fact]
    public void Undefined_legacy_enum_values_fall_back_to_defaults()
    {
        var input = new AppSettings
        {
            DefaultCamera = (CameraFacing)99,
            DefaultResolution = (StreamResolution)(-1),
            Rotation = 45,
            ConnectionPreference = (ConnectionPreference)7,
            LogVerbosity = (LogVerbosity)42
        };
        var result = SettingsValidator.Validate(input);
        Assert.Equal(new AppSettings(), result.Settings);
        Assert.Equal(5, result.Issues.Count);
    }

    [Theory]
    [InlineData(-90)]
    [InlineData(45)]
    [InlineData(360)]
    public void Unsupported_rotation_falls_back_to_zero(int rotation)
    {
        var result = SettingsValidator.Validate(new AppSettings { Rotation = rotation });
        Assert.Equal(0, result.Settings.Rotation);
    }

    [Theory]
    [InlineData(StreamResolution.P720, "720p")]
    [InlineData(StreamResolution.P1080, "1080p")]
    [InlineData(StreamResolution.P1440, "1440p")]
    [InlineData(StreamResolution.P2160, "4K")]
    public void Resolution_has_label(StreamResolution value, string label) => Assert.Equal(label, value.ToLabel());

    [Theory]
    [InlineData(StreamResolution.P720, 1280, 720)]
    [InlineData(StreamResolution.P1080, 1920, 1080)]
    [InlineData(StreamResolution.P1440, 2560, 1440)]
    [InlineData(StreamResolution.P2160, 3840, 2160)]
    public void Resolution_maps_to_size(StreamResolution value, int w, int h)
        => Assert.Equal((w, h), value.ToSize());

    [Fact]
    public void Connection_preference_names_are_stable_because_they_are_persisted_in_settings_json()
        => Assert.Equal(new[] { "Usb", "Wireless" }, Enum.GetNames<ConnectionPreference>());

    [Fact]
    public void Display_defaults_are_dark_16x9_indonesian_and_neutral_scale()
    {
        var defaults = new AppSettings();
        Assert.Equal(ThemeMode.Dark, defaults.ThemeMode);
        Assert.Equal(PreviewAspect.Ratio16x9, defaults.PreviewAspect);
        Assert.Equal(AppLanguage.Indonesian, defaults.Language);
        Assert.Equal(50, defaults.UiScalePercent);
        Assert.True(defaults.ShowConnectionIndicator);
        Assert.Equal("#5CE1E6", defaults.OverlayColor);
    }

    [Fact]
    public void Valid_new_display_settings_are_unchanged()
    {
        var input = new AppSettings
        {
            ThemeMode = ThemeMode.System,
            PreviewAspect = PreviewAspect.Native,
            Language = AppLanguage.English,
            UiScalePercent = 80,
            ShowConnectionIndicator = false,
            OverlayColor = "#FF8800"
        };
        var result = SettingsValidator.Validate(input);
        Assert.True(result.IsClean);
        Assert.Equal(input, result.Settings);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    [InlineData(5000)]
    public void Ui_scale_outside_range_falls_back_to_default(int percent)
    {
        var result = SettingsValidator.Validate(new AppSettings { UiScalePercent = percent });
        Assert.Equal(UiScale.DefaultPercent, result.Settings.UiScalePercent);
        Assert.False(result.IsClean);
    }

    [Theory]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("5CE1E6")]
    public void Invalid_overlay_color_falls_back_to_default(string color)
    {
        var result = SettingsValidator.Validate(new AppSettings { OverlayColor = color });
        Assert.Equal(AppSettings.DefaultOverlayColor, result.Settings.OverlayColor);
    }

    [Fact]
    public void Overlay_color_is_normalized_to_upper_case()
        => Assert.Equal("#5CE1E6", SettingsValidator.Validate(new AppSettings { OverlayColor = "#5ce1e6" }).Settings.OverlayColor);

    [Fact]
    public void Undefined_display_enum_values_fall_back_to_defaults()
    {
        var result = SettingsValidator.Validate(new AppSettings { ThemeMode = (ThemeMode)99, PreviewAspect = (PreviewAspect)99, Language = (AppLanguage)99 });
        Assert.Equal(ThemeMode.Dark, result.Settings.ThemeMode);
        Assert.Equal(PreviewAspect.Ratio16x9, result.Settings.PreviewAspect);
        Assert.Equal(AppLanguage.Indonesian, result.Settings.Language);
    }

    [Theory]
    [InlineData(0, 0.80)]
    [InlineData(25, 0.90)]
    [InlineData(50, 1.00)]
    [InlineData(75, 1.10)]
    [InlineData(100, 1.20)]
    public void Ui_scale_percent_maps_to_factor(int percent, double factor)
        => Assert.Equal(factor, UiScale.ToFactor(percent), 6);

    [Theory]
    [InlineData(-10, 0.80)]
    [InlineData(500, 1.20)]
    public void Ui_scale_factor_is_clamped(int percent, double factor)
        => Assert.Equal(factor, UiScale.ToFactor(percent), 6);

    [Fact]
    public void Preview_aspect_maps_to_ratio_and_native_means_follow_the_frame()
    {
        Assert.Equal(16.0 / 9.0, PreviewAspect.Ratio16x9.ToRatio(), 6);
        Assert.Equal(4.0 / 3.0, PreviewAspect.Ratio4x3.ToRatio(), 6);
        Assert.Equal(1.0, PreviewAspect.Ratio1x1.ToRatio());
        Assert.Equal(0.0, PreviewAspect.Native.ToRatio());
    }

    [Fact]
    public void Full_ukuran_mengikuti_rasio_layar_dalam_batas_virtual_camera()
    {
        Assert.Equal((2400, 1080), PreviewAspectExtensions.FullSize(1080, 20.0 / 9.0));
        Assert.Equal((2340, 1080), PreviewAspectExtensions.FullSize(1080, 13.0 / 6.0));
        Assert.Equal((3840, 1728), PreviewAspectExtensions.FullSize(2160, 20.0 / 9.0));
    }

    [Fact]
    public void New_enum_names_are_stable_because_they_are_persisted_in_settings_json()
    {
        Assert.Equal(new[] { "Dark", "Light", "System" }, Enum.GetNames<ThemeMode>());
        Assert.Equal(new[] { "Ratio16x9", "Ratio4x3", "Native", "Ratio1x1" }, Enum.GetNames<PreviewAspect>());
        Assert.Equal(new[] { "Indonesian", "English" }, Enum.GetNames<AppLanguage>());
    }
}
