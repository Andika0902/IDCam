using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>Memeriksa struktur XAML baru (GridSplitter dan ScrollViewer) sebagai data, tanpa menjalankan WPF.</summary>
public class CameraResizeAndScrollLayoutTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static XElement Root() => XDocument.Load(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml")).Root!;

    /// <summary>Grid utama: anak langsung UserControl.</summary>
    private static XElement MainGrid() => Root().Elements(P + "Grid").Single();

    private static int RowOf(XElement e) => int.Parse((string?)e.Attribute("Grid.Row") ?? "0", CultureInfo.InvariantCulture);

    private static List<XElement> Rows() => MainGrid().Element(P + "Grid.RowDefinitions")!.Elements(P + "RowDefinition").ToList();

    private static List<XElement> ControlPanels()
        => Root().Descendants(P + "Border").Where(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true).ToList();

    private static XElement PanelWith(string text) => ControlPanels().Single(p => p.ToString().Contains(text));

    // ---- 7. GridSplitter

    [Fact]
    public void Grid_utama_punya_empat_baris_Preview_Pembatas_Panel_dan_Footer()
    {
        var rows = Rows();
        Assert.Equal(4, rows.Count);
        Assert.Equal("*", (string?)rows[0].Attribute("Height"));        // preview mendapat ruang terbesar
        Assert.Equal("Auto", (string?)rows[1].Attribute("Height"));     // pembatas punya barisnya sendiri
        Assert.Equal("Auto", (string?)rows[3].Attribute("Height"));
    }

    [Fact]
    public void Ada_satu_GridSplitter_horizontal_di_antara_preview_dan_panel_bawah()
    {
        var splitters = Root().Descendants(P + "GridSplitter").ToList();
        var splitter = Assert.Single(splitters);
        Assert.Equal("Rows", (string?)splitter.Attribute("ResizeDirection"));
        Assert.Equal("Stretch", (string?)splitter.Attribute("HorizontalAlignment"));
        Assert.Equal(1, RowOf(splitter));

        var preview = MainGrid().Elements(P + "Border").Single(b => ((string?)b.Attribute("Background"))?.Contains("PreviewBgBrush") == true);
        var panelGrid = MainGrid().Elements(P + "Grid").Single();
        Assert.Equal(0, RowOf(preview));
        Assert.Equal(2, RowOf(panelGrid));
        Assert.True(RowOf(preview) < RowOf(splitter) && RowOf(splitter) < RowOf(panelGrid));
        Assert.Equal(3, RowOf(MainGrid().Elements(P + "TextBlock").Single()));   // footer di bawah panel
    }

    [Fact]
    public void Pembatas_tidak_menutupi_kontrol_tidak_memakai_margin_dan_tidak_berbagi_baris()
    {
        var splitter = Root().Descendants(P + "GridSplitter").Single();
        Assert.Null(splitter.Attribute("Margin"));
        Assert.Null(splitter.Attribute("Grid.RowSpan"));
        Assert.Null(splitter.Attribute("Panel.ZIndex"));
        // Tidak ada elemen lain di baris pembatas, dan panel bawah tidak memakai margin atas untuk meniru jarak.
        Assert.Single(
            MainGrid().Elements(),
            e => e.Name != P + "Grid.RowDefinitions" && RowOf(e) == 1);
        Assert.Null(MainGrid().Elements(P + "Grid").Single().Attribute("Margin"));
        Assert.Contains("PaneSplitter", (string)splitter.Attribute("Style")!);
    }

    [Fact]
    public void Tinggi_awal_panel_bawah_sekitar_210_sampai_220_px_dan_kedua_area_punya_MinHeight()
    {
        var rows = Rows();
        var panelHeight = double.Parse((string)rows[2].Attribute("Height")!, CultureInfo.InvariantCulture);   // piksel, bukan Auto atau *
        Assert.InRange(panelHeight, 210, 220);

        var previewMin = double.Parse((string)rows[0].Attribute("MinHeight")!, CultureInfo.InvariantCulture);
        var panelMin = double.Parse((string)rows[2].Attribute("MinHeight")!, CultureInfo.InvariantCulture);
        Assert.InRange(previewMin, 100, 400);
        Assert.InRange(panelMin, 100, panelHeight);
        Assert.True(previewMin > 0 && panelMin > 0);
        Assert.True(previewMin + panelMin + 12 < 560, "Dua MinHeight harus muat di jendela terkecil (MinHeight jendela 660).");
    }

    [Fact]
    public void Tidak_ada_tinggi_tetap_atau_margin_pada_preview_sebagai_tiruan_resize()
    {
        var preview = MainGrid().Elements(P + "Border").Single(b => ((string?)b.Attribute("Background"))?.Contains("PreviewBgBrush") == true);
        Assert.Null(preview.Attribute("Height"));
        Assert.Null(preview.Attribute("MaxHeight"));
        Assert.Null(preview.Attribute("Margin"));
        Assert.Equal(5, ControlPanels().Count);              // kelima panel tetap ada
    }

    [Fact]
    public void Gaya_PaneSplitter_ada_dan_hanya_memakai_kunci_tema()
    {
        var doc = XDocument.Load(Path.Combine(XamlFiles.Root, "Themes", "Controls.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = doc.Descendants(P + "Style").Single(s => (string?)s.Attribute(x + "Key") == "PaneSplitter");
        Assert.Equal("GridSplitter", (string?)style.Attribute("TargetType"));
        Assert.DoesNotMatch(@"#[0-9A-Fa-f]{6,8}", style.ToString());
    }

    // ---- 8. ScrollViewer pada Camera dan Filter

    [Theory]
    [InlineData("Cam_Camera}")]
    [InlineData("Cam_Filter}")]
    public void Camera_dan_Filter_punya_satu_ScrollViewer_vertikal_tanpa_scroll_horizontal(string panelKey)
    {
        var panel = PanelWith(panelKey);
        var scroll = Assert.Single(panel.Descendants(P + "ScrollViewer"));
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
        Assert.Empty(scroll.Descendants(P + "ScrollViewer"));    // tidak bersarang
    }

    [Theory]
    [InlineData("Cam_Camera}")]
    [InlineData("Cam_Filter}")]
    public void Judul_panel_berada_di_luar_ScrollViewer_agar_tetap_terlihat(string panelKey)
    {
        var panel = PanelWith(panelKey);
        var scroll = panel.Descendants(P + "ScrollViewer").Single();
        var title = panel.Descendants(P + "TextBlock").First(t => ((string?)t.Attribute("Text"))?.Contains(panelKey) == true);
        Assert.DoesNotContain(title, scroll.DescendantsAndSelf());
        Assert.Equal("Auto", (string?)panel.Descendants(P + "RowDefinition").First().Attribute("Height"));   // baris judul tidak ikut tergulir
        Assert.Equal("*", (string?)panel.Descendants(P + "RowDefinition").Skip(1).First().Attribute("Height"));
    }

    [Fact]
    public void Semua_slider_Filter_dan_Zoom_berada_di_dalam_ScrollViewer_dengan_binding_utuh()
    {
        var filter = PanelWith("Cam_Filter}");
        var scroll = filter.Descendants(P + "ScrollViewer").Single();
        var sliders = scroll.Descendants(P + "Slider").ToList();
        Assert.Equal(6, sliders.Count);
        Assert.Equal(6, filter.Descendants(P + "Slider").Count());
        Assert.All(sliders, s => Assert.Contains("Mode=TwoWay", (string)s.Attribute("Value")!));
        Assert.Contains("Filters.ResetCommand", scroll.ToString());          // tombol Reset ikut tergulir bersama isi

        var camera = PanelWith("Cam_Camera}");
        var zoom = camera.Descendants(P + "ScrollViewer").Single().Descendants(P + "Slider").Single();
        Assert.Contains("Controls.ZoomValue", (string)zoom.Attribute("Value")!);
    }

    [Fact]
    public void Saklar_utama_Filter_ada_di_header_di_luar_ScrollViewer_dan_terikat_ke_ViewModel()
    {
        var filter = PanelWith("Cam_Filter}");
        var scroll = filter.Descendants(P + "ScrollViewer").Single();
        var toggle = Assert.Single(filter.Descendants(P + "CheckBox"));
        Assert.Contains("Filters.IsEnabled", (string)toggle.Attribute("IsChecked")!);
        Assert.Contains("Mode=TwoWay", (string)toggle.Attribute("IsChecked")!);
        Assert.Contains("SwitchToggle", (string)toggle.Attribute("Style")!);
        Assert.Contains("Cam_FilterToggleAria", (string)toggle.Attribute("AutomationProperties.Name")!);
        Assert.DoesNotContain(toggle, scroll.Descendants());                 // tetap terlihat saat slider digulir
        Assert.Contains("Filters.StatusText", filter.ToString());
        Assert.DoesNotContain("Filters.IsEnabled", scroll.ToString());       // saklar tidak ada di area yang tergulir
    }

    [Theory]
    [InlineData("Cam_DeviceCaption")]
    [InlineData("Cam_Image")]
    [InlineData("Cam_OpenSettingsAria")]
    public void Panel_Device_Gambar_dan_Pengaturan_tidak_dijadikan_scrollable(string marker)
        => Assert.Empty(PanelWith(marker).Descendants(P + "ScrollViewer"));

    [Fact]
    public void Scrollbar_tipis_implisit_tetap_dipakai_untuk_semua_ScrollViewer()
    {
        var text = File.ReadAllText(Path.Combine(XamlFiles.Root, "Themes", "Controls.xaml"));
        Assert.Contains("<Style TargetType=\"ScrollBar\">", text);
        Assert.Contains("Value=\"8\"", text);
    }
}
