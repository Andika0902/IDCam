using IDCam.Core.Settings;
using Xunit;

namespace IDCam.Core.Tests;

public class VirtualCameraSettingsTests
{
    [Fact]
    public void Virtual_camera_is_enabled_by_default_and_has_no_duplicate_quality_settings()
    {
        var settings = new AppSettings();
        Assert.True(settings.VirtualCameraEnabled);
        Assert.Equal(StreamResolution.P1080, settings.DefaultResolution);
        Assert.Equal((1920, 1080), settings.DefaultResolution.ToSize());
        Assert.Equal(60, settings.DefaultFrameRate);
        Assert.Null(typeof(AppSettings).GetProperty("VirtualCameraResolution"));
        Assert.Null(typeof(AppSettings).GetProperty("VirtualCameraFrameRate"));
    }

    [Fact]
    public void Legacy_virtual_camera_quality_json_is_ignored_without_breaking_settings_load()
    {
        const string json = "{\"SchemaVersion\":2,\"DefaultResolution\":\"P1440\",\"DefaultFrameRate\":30,\"VirtualCameraResolution\":\"R1280x720\",\"VirtualCameraFrameRate\":60}";
        var parsed = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
            new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });

        var result = SettingsValidator.Validate(parsed);
        Assert.True(result.IsClean);
        Assert.Equal(StreamResolution.P1440, result.Settings.DefaultResolution);
        Assert.Equal(30, result.Settings.DefaultFrameRate);
        Assert.True(result.Settings.VirtualCameraEnabled);
        Assert.Equal(AppSettings.CurrentSchemaVersion, result.Settings.SchemaVersion);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    [InlineData(60)]
    public void Streaming_quality_accepts_supported_frame_rates(int fps)
    {
        var result = SettingsValidator.Validate(new AppSettings { DefaultFrameRate = fps });
        Assert.True(result.IsClean);
        Assert.Equal(fps, result.Settings.DefaultFrameRate);
    }
}
