using System.Windows;
using IDCam.App.ViewModels;
using IDCam.App.Views;
using Xunit;
using System.IO;

namespace IDCam.App.Tests;

public class DisplayLogicTests
{
    [Theory]
    [InlineData(1000, 1000, 16.0 / 9.0, 1000, 562.5)]     // lebar menjadi pembatas
    [InlineData(1600, 400, 16.0 / 9.0, 711.1111, 400)]    // tinggi menjadi pembatas
    [InlineData(800, 800, 4.0 / 3.0, 800, 600)]
    [InlineData(300, 900, 4.0 / 3.0, 300, 225)]
    public void Fit_keeps_the_ratio_inside_the_available_space(double w, double h, double ratio, double expectedW, double expectedH)
    {
        var size = AspectRatioBox.Fit(new Size(w, h), ratio);
        Assert.Equal(expectedW, size.Width, 3);
        Assert.Equal(expectedH, size.Height, 3);
        Assert.Equal(ratio, size.Width / size.Height, 6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Fit_without_a_valid_ratio_returns_the_available_size(double ratio)
        => Assert.Equal(new Size(640, 480), AspectRatioBox.Fit(new Size(640, 480), ratio));

    [Fact]
    public void Fit_with_one_unbounded_axis_follows_the_bounded_axis()
    {
        var byHeight = AspectRatioBox.Fit(new Size(double.PositiveInfinity, 360), 16.0 / 9.0);
        Assert.Equal(640, byHeight.Width, 3);
        var byWidth = AspectRatioBox.Fit(new Size(640, double.PositiveInfinity), 16.0 / 9.0);
        Assert.Equal(360, byWidth.Height, 3);
    }

    [Theory]
    [InlineData("#5ce1e6", true, "#5CE1E6")]
    [InlineData("5CE1E6", true, "#5CE1E6")]
    [InlineData("  #ff8800 ", true, "#FF8800")]
    [InlineData("#12345", false, "")]
    [InlineData("#GGGGGG", false, "")]
    [InlineData("", false, "")]
    [InlineData(null, false, "")]
    public void Overlay_color_text_is_validated_and_normalized(string? text, bool valid, string expected)
    {
        Assert.Equal(valid, OverlayColors.TryNormalize(text, out var hex));
        Assert.Equal(expected, hex);
    }

    [Fact]
    public void Preset_colors_are_all_valid_and_unique()
    {
        Assert.All(OverlayColors.Presets, p => Assert.True(OverlayColors.TryNormalize(p, out _)));
        Assert.Equal(OverlayColors.Presets.Count, OverlayColors.Presets.Distinct().Count());
    }

    [Fact]
    public void Scrollbar_style_is_thin_rounded_and_has_no_arrow_buttons()
    {
        var text = File.ReadAllText(Path.Combine(XamlFiles.Root, "Themes", "Controls.xaml"));
        Assert.Contains("<Style TargetType=\"ScrollBar\">", text);
        Assert.Contains("<Setter Property=\"Width\" Value=\"8\"/>", text);
        Assert.Contains("CornerRadius=\"3\"", text);
        Assert.DoesNotContain("LineUpCommand", text);
        Assert.DoesNotContain("LineDownCommand", text);
    }
}
