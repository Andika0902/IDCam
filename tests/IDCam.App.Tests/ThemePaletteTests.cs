using IDCam.App.Services;
using IDCam.Core.Settings;
using Xunit;

namespace IDCam.App.Tests;

public class ThemePaletteTests
{
    [Fact]
    public void Dark_and_light_palettes_define_exactly_the_same_keys()
        => Assert.Equal(XamlFiles.PaletteKeys("Palette.Dark.xaml").OrderBy(k => k), XamlFiles.PaletteKeys("Palette.Light.xaml").OrderBy(k => k));

    [Fact]
    public void Every_brush_used_by_the_app_exists_in_both_palettes()
    {
        var used = XamlFiles.References(@"\{DynamicResource (\w+Brush)\}").ToList();
        Assert.NotEmpty(used);

        var dark = XamlFiles.PaletteKeys("Palette.Dark.xaml");
        var light = XamlFiles.PaletteKeys("Palette.Light.xaml");

        Assert.All(used, key => Assert.Contains(key, dark));
        Assert.All(used, key => Assert.Contains(key, light));
    }

    [Fact]
    public void Palette_brushes_are_never_referenced_statically_because_static_references_cannot_follow_a_theme_switch()
        => Assert.DoesNotContain(
            XamlFiles.References(@"\{StaticResource (\w+Brush)\}"),
            key => true);

    [Fact]
    public void Palettes_use_the_chosen_base_colors()
    {
        Assert.Equal("#222831", XamlFiles.PaletteColor("Palette.Dark.xaml", "BgBrush"));
        Assert.Equal("#393E46", XamlFiles.PaletteColor("Palette.Dark.xaml", "SurfaceBrush"));
        Assert.Equal("#00ADB5", XamlFiles.PaletteColor("Palette.Dark.xaml", "AccentBrush"));
        Assert.Equal("#EEEEEE", XamlFiles.PaletteColor("Palette.Dark.xaml", "TextBrush"));
        Assert.Equal("#F9F7F7", XamlFiles.PaletteColor("Palette.Light.xaml", "BgBrush"));
        Assert.Equal("#DBE2EF", XamlFiles.PaletteColor("Palette.Light.xaml", "SurfaceBrush"));
        Assert.Equal("#3F72AF", XamlFiles.PaletteColor("Palette.Light.xaml", "AccentBrush"));
        Assert.Equal("#112D4E", XamlFiles.PaletteColor("Palette.Light.xaml", "TextBrush"));
    }

    [Theory]
    [InlineData("Palette.Dark.xaml")]
    [InlineData("Palette.Light.xaml")]
    public void Palette_meets_wcag_contrast_for_text_and_controls(string file)
    {
        string C(string key) => XamlFiles.PaletteColor(file, key);
        foreach (var (fg, bg) in new[] { ("TextBrush", "BgBrush"), ("TextBrush", "SurfaceBrush"), ("TextBrush", "RaisedBrush"), ("MutedBrush", "BgBrush"),
                     ("MutedBrush", "SurfaceBrush"), ("MutedBrush", "RaisedBrush"), ("OnAccentBrush", "AccentBrush"), ("DangerBrush", "SurfaceBrush"),
                     ("WarnBrush", "SurfaceBrush"), ("SignalBrush", "SurfaceBrush") })
            Assert.True(Contrast.Ratio(C(fg), C(bg)) >= 4.5, $"{file}: {fg} di atas {bg} = {Contrast.Ratio(C(fg), C(bg)):0.00}");

        foreach (var (fg, bg) in new[] { ("ControlLineBrush", "SurfaceBrush"), ("ControlLineBrush", "RaisedBrush"), ("AccentBrush", "SurfaceBrush") })
            Assert.True(Contrast.Ratio(C(fg), C(bg)) >= 3.0, $"{file}: {fg} di atas {bg} = {Contrast.Ratio(C(fg), C(bg)):0.00}");
    }

    [Theory]
    [InlineData(ThemeMode.Dark, true, false)]
    [InlineData(ThemeMode.Dark, false, false)]
    [InlineData(ThemeMode.Light, true, true)]
    [InlineData(ThemeMode.Light, false, true)]
    [InlineData(ThemeMode.System, true, true)]
    [InlineData(ThemeMode.System, false, false)]
    public void Theme_resolver_follows_mode_and_only_asks_windows_for_system(ThemeMode mode, bool systemIsLight, bool expectedLight)
        => Assert.Equal(expectedLight, ThemeResolver.IsLight(mode, () => systemIsLight));

    [Fact]
    public void Dark_and_light_modes_do_not_consult_windows()
    {
        var asked = false;
        Assert.False(ThemeResolver.IsLight(ThemeMode.Dark, () => asked = true));
        Assert.True(ThemeResolver.IsLight(ThemeMode.Light, () => asked = true));
        Assert.False(asked);
    }
}

internal static class Contrast
{
    public static double Ratio(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05) / (lb + 0.05);
    }

    private static double Luminance(string hex)
    {
        // Warna palet #RRGGBB (brush berisi alfa, mis. thumb scrollbar, tidak dipakai di sini).
        var h = hex.TrimStart('#');
        if (h.Length == 8) h = h[2..];
        double Channel(int i)
        {
            var c = Convert.ToInt32(h.Substring(i, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
