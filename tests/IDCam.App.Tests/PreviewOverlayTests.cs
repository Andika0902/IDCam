using System.IO;
using System.Xml.Linq;
using Xunit;

namespace IDCam.App.Tests;

public class PreviewOverlayTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Preview_fills_the_selected_aspect_without_stretching_pixels()
    {
        var view = XDocument.Load(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml"));
        var box = view.Descendants().Single(e => e.Name.LocalName == "AspectRatioBox");
        Assert.Contains("PreviewAspectRatio", (string?)box.Attribute("Ratio"));
        var image = box.Descendants(Presentation + "Image").Single();
        Assert.Equal("UniformToFill", (string?)image.Attribute("Stretch"));
        Assert.Equal("True", (string?)box.Element(Presentation + "Grid")?.Attribute("ClipToBounds"));
    }

    [Fact]
    public void Grid_has_four_visible_lines_bound_to_the_grid_setting()
    {
        var view = XDocument.Load(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml"));
        var grid = view.Descendants(Presentation + "Grid")
            .Single(e => ((string?)e.Attribute("Visibility"))?.Contains("IsGridVisible") == true);
        var lines = grid.Elements(Presentation + "Border").ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal(2, lines.Count(e => e.Attribute("Width") is not null));
        Assert.Equal(2, lines.Count(e => e.Attribute("Height") is not null));
        Assert.All(lines, e => Assert.Contains("OverlayGridBrush", (string?)e.Attribute("Background")));
    }
}
