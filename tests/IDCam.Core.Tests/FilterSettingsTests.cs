using IDCam.Core.Imaging;
using IDCam.Core.Settings;
using Xunit;

namespace IDCam.Core.Tests;

public class FilterSettingsTests
{
    [Fact]
    public void Default_adalah_netral_sesuai_spesifikasi()
    {
        var f = new FilterSettings();
        Assert.Equal(0, f.Brightness);
        Assert.Equal(100, f.Contrast);
        Assert.Equal(100, f.Saturation);
        Assert.Equal(0, f.Temperature);
        Assert.Equal(0, f.Sharpness);
        Assert.Equal(1.0, f.Gamma);
        Assert.True(f.IsDefault);
        Assert.False(f.HasColorAdjustment);
        Assert.True(f.IsValid);
        Assert.Equal(f, FilterSettings.Default);
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0, 1.0)]
    [InlineData(0, 99, 0, 0, 0, 1.0)]
    [InlineData(0, 0, 101, 0, 0, 1.0)]
    [InlineData(0, 0, 0, 1, 0, 1.0)]
    [InlineData(0, 0, 0, 0, 1, 1.0)]
    [InlineData(0, 0, 0, 0, 0, 1.1)]
    public void Perubahan_satu_parameter_saja_membuat_filter_aktif(int b, int cDelta, int sDelta, int t, int sh, double g)
    {
        var f = new FilterSettings { Brightness = b, Contrast = 100 + cDelta, Saturation = 100 + sDelta, Temperature = t, Sharpness = sh, Gamma = g };
        Assert.False(f.IsDefault);
    }

    [Fact]
    public void Hanya_sharpness_tidak_dihitung_sebagai_penyesuaian_warna()
    {
        var f = new FilterSettings { Sharpness = 50 };
        Assert.False(f.HasColorAdjustment);
        Assert.False(f.IsDefault);
    }

    [Theory]
    [InlineData(-100, true)] [InlineData(100, true)] [InlineData(-101, false)] [InlineData(101, false)]
    public void Rentang_brightness(int value, bool valid) => Assert.Equal(valid, new FilterSettings { Brightness = value }.IsValid);

    [Theory]
    [InlineData(0, true)] [InlineData(200, true)] [InlineData(-1, false)] [InlineData(201, false)]
    public void Rentang_contrast(int value, bool valid) => Assert.Equal(valid, new FilterSettings { Contrast = value }.IsValid);

    [Theory]
    [InlineData(0, true)] [InlineData(200, true)] [InlineData(-1, false)] [InlineData(201, false)]
    public void Rentang_saturation(int value, bool valid) => Assert.Equal(valid, new FilterSettings { Saturation = value }.IsValid);

    [Theory]
    [InlineData(-100, true)] [InlineData(100, true)] [InlineData(-101, false)] [InlineData(101, false)]
    public void Rentang_temperature(int value, bool valid) => Assert.Equal(valid, new FilterSettings { Temperature = value }.IsValid);

    [Theory]
    [InlineData(0, true)] [InlineData(100, true)] [InlineData(-1, false)] [InlineData(101, false)]
    public void Rentang_sharpness(int value, bool valid) => Assert.Equal(valid, new FilterSettings { Sharpness = value }.IsValid);

    [Theory]
    [InlineData(0.5, true)] [InlineData(2.0, true)] [InlineData(1.0, true)] [InlineData(0.49, false)] [InlineData(2.01, false)]
    [InlineData(double.NaN, false)] [InlineData(double.PositiveInfinity, false)]
    public void Rentang_gamma(double value, bool valid) => Assert.Equal(valid, new FilterSettings { Gamma = value }.IsValid);

    [Fact]
    public void Clamped_menjepit_semua_parameter_dan_gamma_NaN_menjadi_default()
    {
        var wild = new FilterSettings { Brightness = 900, Contrast = -5, Saturation = 999, Temperature = -999, Sharpness = 500, Gamma = double.NaN };
        var c = wild.Clamped();
        Assert.True(c.IsValid);
        Assert.Equal(100, c.Brightness);
        Assert.Equal(0, c.Contrast);
        Assert.Equal(200, c.Saturation);
        Assert.Equal(-100, c.Temperature);
        Assert.Equal(100, c.Sharpness);
        Assert.Equal(1.0, c.Gamma);
        Assert.Equal(2.0, new FilterSettings { Gamma = 50 }.Clamped().Gamma);
    }

    [Fact]
    public void Reset_adalah_kembali_ke_Default()
    {
        var changed = new FilterSettings { Brightness = 30, Gamma = 1.5, Sharpness = 40 };
        Assert.False(changed.IsDefault);
        Assert.True(FilterSettings.Default.IsDefault);
        Assert.Equal(FilterSettings.Default, new FilterSettings());
    }
}

public class FilterValidationTests
{
    [Fact]
    public void AppSettings_default_memuat_filter_netral()
    {
        Assert.True(new AppSettings().Filters.IsDefault);
        Assert.True(SettingsValidator.Validate(new AppSettings()).IsClean);
    }

    [Fact]
    public void Filter_valid_dipertahankan_apa_adanya()
    {
        var f = new FilterSettings { Brightness = -20, Contrast = 150, Saturation = 80, Temperature = 35, Sharpness = 60, Gamma = 1.4 };
        var result = SettingsValidator.Validate(new AppSettings { Filters = f });
        Assert.True(result.IsClean);
        Assert.Equal(f, result.Settings.Filters);
    }

    [Theory]
    [InlineData("Brightness")] [InlineData("Contrast")] [InlineData("Saturation")] [InlineData("Temperature")] [InlineData("Sharpness")] [InlineData("Gamma")]
    public void Nilai_di_luar_rentang_diganti_default_hanya_untuk_parameter_itu(string name)
    {
        var good = new FilterSettings { Brightness = 10, Contrast = 120, Saturation = 90, Temperature = 5, Sharpness = 20, Gamma = 1.2 };
        var bad = name switch
        {
            "Brightness" => good with { Brightness = 500 },
            "Contrast" => good with { Contrast = -3 },
            "Saturation" => good with { Saturation = 201 },
            "Temperature" => good with { Temperature = -300 },
            "Sharpness" => good with { Sharpness = 101 },
            _ => good with { Gamma = 9.0 }
        };
        var result = SettingsValidator.Validate(new AppSettings { Filters = bad });

        Assert.False(result.IsClean);
        Assert.Contains(result.Issues, i => i.Contains("Filters." + name));
        Assert.True(result.Settings.Filters.IsValid);
        // parameter lain tidak ikut berubah
        if (name != "Brightness") Assert.Equal(10, result.Settings.Filters.Brightness);
        if (name != "Contrast") Assert.Equal(120, result.Settings.Filters.Contrast);
        if (name != "Saturation") Assert.Equal(90, result.Settings.Filters.Saturation);
        if (name != "Temperature") Assert.Equal(5, result.Settings.Filters.Temperature);
        if (name != "Sharpness") Assert.Equal(20, result.Settings.Filters.Sharpness);
        if (name != "Gamma") Assert.Equal(1.2, result.Settings.Filters.Gamma);
    }

    [Fact]
    public void Gamma_NaN_dan_Filters_null_aman()
    {
        var nan = SettingsValidator.Validate(new AppSettings { Filters = new FilterSettings { Gamma = double.NaN } });
        Assert.Equal(1.0, nan.Settings.Filters.Gamma);

        var nullFilters = SettingsValidator.Validate(new AppSettings { Filters = null! });
        Assert.True(nullFilters.Settings.Filters.IsDefault);
        Assert.False(nullFilters.IsClean);
    }

    [Fact]
    public void Pengaturan_lain_tidak_terpengaruh_validasi_filter()
    {
        var input = new AppSettings { ConnectionPreference = ConnectionPreference.Wireless, DefaultCamera = CameraFacing.Front, Rotation = 180, MirrorImage = true, Filters = new FilterSettings { Brightness = 999 } };
        var s = SettingsValidator.Validate(input).Settings;
        Assert.Equal(ConnectionPreference.Wireless, s.ConnectionPreference);
        Assert.Equal(CameraFacing.Front, s.DefaultCamera);
        Assert.Equal(180, s.Rotation);
        Assert.True(s.MirrorImage);
    }
}

public class ZoomMathTests
{
    [Fact]
    public void Langkah_native_adalah_17_per_16()
    {
        Assert.Equal(1.0625, ZoomMath.NativeStep);
        Assert.Equal(1.0, ZoomMath.NativeRatio(0));
        Assert.Equal(1.0625, ZoomMath.NativeRatio(1), 9);
        Assert.Equal(1.0, ZoomMath.NativeRatio(-4));
    }

    [Theory]
    [InlineData(10.0, 37)]
    [InlineData(2.0, 11)]
    [InlineData(1.0, 0)]
    [InlineData(0.8, 0)]
    [InlineData(double.NaN, 0)]
    public void Tingkat_native_tertinggi_tidak_melewati_batas_kamera(double max, int expected)
        => Assert.Equal(expected, ZoomMath.MaxNativeIndex(max));

    [Fact]
    public void Rasio_maksimum_yang_dicapai_tidak_pernah_melebihi_batas_kamera()
    {
        foreach (var max in new[] { 1.5, 2.0, 3.0, 5.0, 7.5, 10.0, 20.0 })
        {
            var reach = ZoomMath.NativeMaxReachable(max);
            Assert.True(reach <= max + 1e-9);
            Assert.True(reach * ZoomMath.NativeStep > max);   // tingkat berikutnya sudah melewati batas
        }
        Assert.Equal(1.0, ZoomMath.NativeMaxReachable(1.0));
    }

    [Theory]
    [InlineData(1.0, 0)]
    [InlineData(0.5, 0)]
    [InlineData(1.5, 7)]
    [InlineData(2.0, 11)]
    [InlineData(100.0, 37)]
    public void Rasio_dipetakan_ke_tingkat_terdekat_dan_dijepit(double ratio, int expected)
        => Assert.Equal(expected, ZoomMath.NativeIndex(ratio, 37));

    [Fact]
    public void Pemetaan_rasio_tingkat_bolak_balik_konsisten()
    {
        for (var i = 0; i <= 37; i++) Assert.Equal(i, ZoomMath.NativeIndex(ZoomMath.NativeRatio(i), 37));
    }

    [Theory]
    [InlineData(1.0, 1.0)] [InlineData(0.2, 1.0)] [InlineData(2.5, 2.5)] [InlineData(9.0, 4.0)] [InlineData(double.NaN, 1.0)]
    public void Zoom_digital_dijepit_1_sampai_4(double input, double expected) => Assert.Equal(expected, ZoomMath.ClampDigital(input));
}
