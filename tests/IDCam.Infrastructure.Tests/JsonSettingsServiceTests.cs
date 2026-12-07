using IDCam.Core.Settings;
using IDCam.Infrastructure;
using IDCam.Infrastructure.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Infrastructure.Tests;

public sealed class JsonSettingsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "idcam-tests-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public JsonSettingsServiceTests() => _paths = new AppPaths(_root);

    private JsonSettingsService Create() => new(_paths, NullLogger<JsonSettingsService>.Instance);

    [Fact]
    public async Task Missing_file_loads_defaults()
    {
        var sut = Create();
        await sut.LoadAsync();
        Assert.Equal(new AppSettings(), sut.Current);
    }

    [Fact]
    public async Task Installer_language_is_applied_once_and_persisted_over_existing_settings()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            """{"Language": "Indonesian", "DefaultFrameRate": 60}""");
        await File.WriteAllTextAsync(_paths.InstallerLanguageFile, "english");

        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(AppLanguage.English, sut.Current.Language);
        Assert.False(File.Exists(_paths.InstallerLanguageFile));

        // Setelah marker dikonsumsi, pengaturan bahasa aplikasi menjadi sumber kebenaran.
        await sut.UpdateAsync(current => current with { Language = AppLanguage.Indonesian });
        var restarted = Create();
        await restarted.LoadAsync();
        Assert.Equal(AppLanguage.Indonesian, restarted.Current.Language);
    }

    [Fact]
    public async Task Installer_language_is_used_when_settings_file_does_not_exist()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.InstallerLanguageFile, "indonesian");
        var sut = Create();

        await sut.LoadAsync();

        Assert.Equal(AppLanguage.Indonesian, sut.Current.Language);
        Assert.True(File.Exists(_paths.SettingsFile));
        Assert.False(File.Exists(_paths.InstallerLanguageFile));
    }

    [Fact]
    public async Task Save_then_load_round_trips()
    {
        var expected = new AppSettings { DefaultCamera = CameraFacing.Front, DefaultFrameRate = 60, LogVerbosity = LogVerbosity.Debug };
        await Create().SaveAsync(expected);

        var other = Create();
        await other.LoadAsync();
        Assert.Equal(expected, other.Current);
    }

    [Fact]
    public async Task Legacy_file_without_display_options_loads_with_safe_defaults()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{ \"SchemaVersion\": 1, \"DefaultCamera\": \"Front\", \"DefaultResolution\": \"P720\", \"DefaultFrameRate\": 60, " +
            "\"Rotation\": 90, \"MirrorImage\": true, \"ConnectionPreference\": \"Wireless\", \"LogVerbosity\": \"Debug\" }");
        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(CameraFacing.Front, sut.Current.DefaultCamera);
        Assert.Equal(StreamResolution.P720, sut.Current.DefaultResolution);
        Assert.Equal(60, sut.Current.DefaultFrameRate);
        Assert.Equal(90, sut.Current.Rotation);
        Assert.True(sut.Current.MirrorImage);
        Assert.True(sut.Current.ShowStreamInfo);
        Assert.False(sut.Current.ShowCompositionGrid);
    }

    [Fact]
    public async Task Display_options_round_trip()
    {
        await Create().SaveAsync(new AppSettings { ShowStreamInfo = false, ShowCompositionGrid = true });

        var other = Create();
        await other.LoadAsync();
        Assert.False(other.Current.ShowStreamInfo);
        Assert.True(other.Current.ShowCompositionGrid);
    }

    [Fact]
    public async Task Save_normalizes_invalid_values()
    {
        var saved = await Create().SaveAsync(new AppSettings { DefaultFrameRate = 144 });
        Assert.Equal(60, saved.DefaultFrameRate);
    }

    [Fact]
    public async Task Corrupt_file_falls_back_to_defaults()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile, "{ ini bukan json");
        var sut = Create();
        await sut.LoadAsync();
        Assert.Equal(new AppSettings(), sut.Current);
    }

    [Fact]
    public async Task Oversized_file_is_ignored()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile, new string(' ', 100 * 1024));
        var sut = Create();
        await sut.LoadAsync();
        Assert.Equal(new AppSettings(), sut.Current);
    }

    [Fact]
    public async Task Save_leaves_no_temp_files_and_raises_Changed()
    {
        var sut = Create();
        AppSettings? received = null;
        sut.Changed += (_, s) => received = s;

        await sut.SaveAsync(new AppSettings { ConnectionPreference = ConnectionPreference.Wireless });

        Assert.NotNull(received);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Reset_restores_defaults()
    {
        var sut = Create();
        await sut.SaveAsync(new AppSettings { DefaultFrameRate = 60 });
        await sut.ResetAsync();
        Assert.Equal(new AppSettings(), sut.Current);
    }

    [Fact]
    public async Task Existing_settings_file_with_the_wireless_preference_still_loads_unchanged()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{\n  \"SchemaVersion\": 1,\n  \"DefaultCamera\": \"Front\",\n  \"DefaultResolution\": \"P1080\",\n  \"DefaultFrameRate\": 60,\n" +
            "  \"Rotation\": 90,\n  \"MirrorImage\": true,\n  \"ConnectionPreference\": \"Wireless\",\n  \"LogVerbosity\": \"Debug\"\n}");

        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(ConnectionPreference.Wireless, sut.Current.ConnectionPreference);
        Assert.Equal(CameraFacing.Front, sut.Current.DefaultCamera);
        Assert.Equal(60, sut.Current.DefaultFrameRate);
        Assert.Equal(90, sut.Current.Rotation);
        Assert.Equal(LogVerbosity.Debug, sut.Current.LogVerbosity);
    }

    [Fact]
    public async Task Schema_v1_file_migrates_with_new_display_defaults_and_keeps_old_values()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{ \"SchemaVersion\": 1, \"DefaultCamera\": \"Front\", \"DefaultResolution\": \"P720\", \"DefaultFrameRate\": 60, " +
            "\"Rotation\": 90, \"MirrorImage\": true, \"ConnectionPreference\": \"Wireless\", \"LogVerbosity\": \"Debug\", " +
            "\"ShowStreamInfo\": false, \"ShowCompositionGrid\": true }");
        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(CameraFacing.Front, sut.Current.DefaultCamera);
        Assert.False(sut.Current.ShowStreamInfo);
        Assert.True(sut.Current.ShowCompositionGrid);
        Assert.Equal(ThemeMode.Dark, sut.Current.ThemeMode);
        Assert.Equal(PreviewAspect.Ratio16x9, sut.Current.PreviewAspect);
        Assert.Equal(AppLanguage.Indonesian, sut.Current.Language);
        Assert.Equal(UiScale.DefaultPercent, sut.Current.UiScalePercent);
        Assert.True(sut.Current.ShowConnectionIndicator);
        Assert.Equal(AppSettings.CurrentSchemaVersion, sut.Current.SchemaVersion);
    }

    [Fact]
    public async Task New_display_settings_round_trip()
    {
        var expected = new AppSettings
        {
            ThemeMode = ThemeMode.Light,
            PreviewAspect = PreviewAspect.Ratio4x3,
            Language = AppLanguage.English,
            UiScalePercent = 70,
            ShowConnectionIndicator = false,
            OverlayColor = "#FF8800"
        };
        await Create().SaveAsync(expected);

        var other = Create();
        await other.LoadAsync();
        Assert.Equal(expected, other.Current);
    }

    [Fact]
    public async Task Corrupt_new_values_in_file_are_repaired_without_losing_other_settings()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{ \"SchemaVersion\": 2, \"DefaultFrameRate\": 60, \"UiScalePercent\": 900, \"OverlayColor\": \"merah\" }");
        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(60, sut.Current.DefaultFrameRate);
        Assert.Equal(UiScale.DefaultPercent, sut.Current.UiScalePercent);
        Assert.Equal(AppSettings.DefaultOverlayColor, sut.Current.OverlayColor);
    }

    [Fact]
    public async Task Filter_values_survive_restart_exactly()
    {
        var filters = new FilterSettings { Brightness = 20, Contrast = 140, Saturation = 60, Temperature = -15, Sharpness = 45, Gamma = 1.25 };
        await Create().UpdateAsync(s => s with { Filters = filters });

        var restarted = Create();
        await restarted.LoadAsync();                      // seperti aplikasi dibuka kembali
        Assert.Equal(filters, restarted.Current.Filters);
    }

    [Fact]
    public async Task Update_applies_to_the_latest_value_so_concurrent_saves_do_not_overwrite_each_other()
    {
        var sut = Create();
        await sut.LoadAsync();
        var filters = new FilterSettings { Brightness = 33, Gamma = 1.4 };

        // 40 penulisan bersamaan: separuh mengubah filter, separuh mengubah rotasi/cermin. Dengan "baca salinan lalu simpan" salah satu pasti hilang.
        var tasks = Enumerable.Range(0, 40).Select(i => i % 2 == 0
            ? sut.UpdateAsync(s => s with { Filters = filters })
            : sut.UpdateAsync(s => s with { Rotation = 180, MirrorImage = true }));
        await Task.WhenAll(tasks);

        var reloaded = Create();
        await reloaded.LoadAsync();
        Assert.Equal(filters, reloaded.Current.Filters);
        Assert.Equal(180, reloaded.Current.Rotation);
        Assert.True(reloaded.Current.MirrorImage);
    }

    [Fact]
    public async Task Update_validates_and_raises_Changed_once_with_the_saved_value()
    {
        var sut = Create();
        await sut.LoadAsync();
        var seen = new List<AppSettings>();
        sut.Changed += (_, s) => seen.Add(s);

        var saved = await sut.UpdateAsync(s => s with { Filters = new FilterSettings { Brightness = 5000 } });   // di luar rentang

        Assert.True(saved.Filters.IsValid);
        Assert.Single(seen);
        Assert.Equal(saved, seen[0]);
    }

    [Fact]
    public async Task Legacy_file_without_filters_keeps_default_filters_and_is_upgraded_without_losing_other_values()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile, "{ \"DefaultCamera\": \"Front\", \"Rotation\": 90 }");
        var sut = Create();
        await sut.LoadAsync();
        Assert.True(sut.Current.Filters.IsDefault);

        await sut.UpdateAsync(s => s with { Filters = new FilterSettings { Contrast = 120 } });
        var again = Create();
        await again.LoadAsync();
        Assert.Equal(CameraFacing.Front, again.Current.DefaultCamera);
        Assert.Equal(90, again.Current.Rotation);
        Assert.Equal(120, again.Current.Filters.Contrast);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

public sealed class FilterSettingsJsonTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "idcam-tests-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public FilterSettingsJsonTests() => _paths = new AppPaths(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private JsonSettingsService Create() => new(_paths, NullLogger<JsonSettingsService>.Instance);

    [Fact]
    public async Task Berkas_lama_tanpa_bagian_Filters_dimuat_dengan_filter_netral_dan_pengaturan_koneksi_utuh()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{ \"SchemaVersion\": 2, \"DefaultCamera\": \"Front\", \"DefaultResolution\": \"P720\", \"DefaultFrameRate\": 60, \"Rotation\": 90, " +
            "\"MirrorImage\": true, \"ConnectionPreference\": \"Wireless\", \"LogVerbosity\": \"Debug\" }");
        var sut = Create();
        await sut.LoadAsync();

        Assert.True(sut.Current.Filters.IsDefault);
        Assert.Equal(ConnectionPreference.Wireless, sut.Current.ConnectionPreference);
        Assert.Equal(CameraFacing.Front, sut.Current.DefaultCamera);
        Assert.Equal(90, sut.Current.Rotation);
        Assert.True(sut.Current.MirrorImage);
    }

    [Fact]
    public async Task Filter_disimpan_dan_dimuat_kembali()
    {
        var filters = new FilterSettings { Brightness = 25, Contrast = 130, Saturation = 70, Temperature = -15, Sharpness = 45, Gamma = 1.3 };
        await Create().SaveAsync(new AppSettings { Filters = filters });
        var other = Create();
        await other.LoadAsync();
        Assert.Equal(filters, other.Current.Filters);
    }

    [Fact]
    public async Task Nilai_filter_rusak_di_berkas_diperbaiki_tanpa_menghapus_pengaturan_lain()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile,
            "{ \"SchemaVersion\": 2, \"ConnectionPreference\": \"Wireless\", \"Rotation\": 180, " +
            "\"Filters\": { \"Brightness\": 40, \"Contrast\": 999, \"Gamma\": 7.5, \"Sharpness\": 20 } }");
        var sut = Create();
        await sut.LoadAsync();

        Assert.Equal(40, sut.Current.Filters.Brightness);     // yang valid dipertahankan
        Assert.Equal(20, sut.Current.Filters.Sharpness);
        Assert.Equal(100, sut.Current.Filters.Contrast);      // di luar rentang -> default
        Assert.Equal(1.0, sut.Current.Filters.Gamma);
        Assert.Equal(ConnectionPreference.Wireless, sut.Current.ConnectionPreference);
        Assert.Equal(180, sut.Current.Rotation);
    }

    [Fact]
    public async Task Filters_null_di_berkas_memakai_default()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_paths.SettingsFile, "{ \"SchemaVersion\": 2, \"Filters\": null, \"Rotation\": 90 }");
        var sut = Create();
        await sut.LoadAsync();
        Assert.True(sut.Current.Filters.IsDefault);
        Assert.Equal(90, sut.Current.Rotation);
    }

    [Fact]
    public async Task Status_senter_tidak_ada_di_berkas_pengaturan()
    {
        await Create().SaveAsync(new AppSettings { Filters = new FilterSettings { Brightness = 5 } });
        var json = await File.ReadAllTextAsync(_paths.SettingsFile);
        Assert.DoesNotContain("Torch", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Flash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Zoom", json, StringComparison.OrdinalIgnoreCase);
    }
}
