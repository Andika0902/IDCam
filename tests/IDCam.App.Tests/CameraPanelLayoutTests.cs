using System.Text.RegularExpressions;
using System.Xml.Linq;
using IDCam.Core.Settings;
using Xunit;
using System.IO;

namespace IDCam.App.Tests;

/// <summary>Memeriksa susunan panel di CameraView.xaml sebagai data (tanpa menjalankan WPF).</summary>
public class CameraPanelLayoutTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static XElement Load() => XDocument.Load(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml")).Root!;

    /// <summary>Panel kontrol = Border bergaya Panel; tanpa atribut Grid.Column berarti kolom 0 (Perangkat). Diurutkan menurut kolom.</summary>
    private static List<(int Column, XElement Panel)> Panels()
        => Load().Descendants(P + "Border")
            .Where(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true)
            .Select(b => (Column: int.Parse((string?)b.Attribute("Grid.Column") ?? "0"), Panel: b))
            .OrderBy(x => x.Column).ToList();

    private static XElement PanelWith(string text) => Panels().Single(p => p.Panel.ToString().Contains(text)).Panel;

    [Fact]
    public void Lima_panel_berurutan_Perangkat_Kamera_Gambar_Filter_Pengaturan()
    {
        var panels = Panels();
        Assert.Equal(5, panels.Count);
        Assert.Contains("Cam_DeviceCaption", panels[0].Panel.ToString());
        Assert.Contains("Cam_Camera}", panels[1].Panel.ToString());
        Assert.Contains("Cam_Image", panels[2].Panel.ToString());
        Assert.Contains("Cam_Filter}", panels[3].Panel.ToString());
        Assert.Contains("Cam_Settings", panels[4].Panel.ToString());
    }

    [Fact]
    public void Pengaturan_tetap_paling_kanan_dan_tombolnya_tidak_berubah()
    {
        var last = Panels().Last();
        Assert.Equal(8, last.Column);
        var xml = last.Panel.ToString();
        Assert.Contains("OpenSettingsCommand", xml);
        Assert.Contains("Cam_OpenSettingsAria", xml);
    }

    [Fact]
    public void Panel_Ponsel_sudah_menjadi_Filter()
    {
        var text = File.ReadAllText(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml"));
        Assert.DoesNotContain("Cam_Phone", text);
        Assert.DoesNotContain("Cam_PhoneNote", text);
        Assert.Contains("{loc:Loc Cam_Filter}", text);
    }

    [Fact]
    public void Senter_dan_zoom_berada_di_panel_Kamera_bukan_di_Gambar_atau_Filter()
    {
        var camera = PanelWith("Cam_Camera}").ToString();
        Assert.Contains("Controls.TorchOn", camera);
        Assert.Contains("Controls.IsTorchAvailable", camera);
        Assert.Contains("Controls.ZoomValue", camera);
        Assert.Contains("Controls.ZoomText", camera);
        Assert.Contains("Controls.ResetZoomCommand", camera);
        Assert.Contains("Camera, Mode=TwoWay", camera);          // pilihan Back/Front tetap ada
        Assert.Contains("CameraChoices", camera);

        foreach (var other in new[] { PanelWith("Cam_Image"), PanelWith("Cam_Filter}") }.Select(e => e.ToString()))
        {
            Assert.DoesNotContain("Controls.", other);
            Assert.DoesNotContain("Cam_Torch", other);
            Assert.DoesNotContain("Cam_Zoom", other);
        }
    }

    [Fact]
    public void Rotasi_dan_cermin_tetap_di_panel_Gambar_dan_tidak_pindah_ke_Filter()
    {
        var image = PanelWith("Cam_Image").ToString();
        Assert.Contains("Cam_Rotation", image);
        Assert.Contains("RotationChoices", image);
        Assert.Contains("Cam_Mirror", image);
        Assert.Contains("Binding Mirror", image);
        Assert.DoesNotContain("Filters.", image);

        var filter = PanelWith("Cam_Filter}").ToString();
        Assert.DoesNotContain("Rotation", filter);
        Assert.DoesNotContain("Mirror", filter);
    }

    [Fact]
    public void Panel_Filter_punya_enam_slider_dengan_rentang_sesuai_FilterSettings_dan_tombol_reset()
    {
        var filter = PanelWith("Cam_Filter}");
        var sliders = filter.Descendants(P + "Slider").ToDictionary(
            s => Regex.Match((string)s.Attribute("Value")!, @"Filters\.(\w+)").Groups[1].Value,
            s => (Min: double.Parse((string)s.Attribute("Minimum")!, System.Globalization.CultureInfo.InvariantCulture),
                  Max: double.Parse((string)s.Attribute("Maximum")!, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(new[] { "Brightness", "Contrast", "Gamma", "Saturation", "Sharpness", "Temperature" }, sliders.Keys.OrderBy(k => k).ToArray());
        Assert.Equal((FilterSettings.BrightnessMin, FilterSettings.BrightnessMax), ((int)sliders["Brightness"].Min, (int)sliders["Brightness"].Max));
        Assert.Equal((FilterSettings.ContrastMin, FilterSettings.ContrastMax), ((int)sliders["Contrast"].Min, (int)sliders["Contrast"].Max));
        Assert.Equal((FilterSettings.SaturationMin, FilterSettings.SaturationMax), ((int)sliders["Saturation"].Min, (int)sliders["Saturation"].Max));
        Assert.Equal((FilterSettings.TemperatureMin, FilterSettings.TemperatureMax), ((int)sliders["Temperature"].Min, (int)sliders["Temperature"].Max));
        Assert.Equal((FilterSettings.SharpnessMin, FilterSettings.SharpnessMax), ((int)sliders["Sharpness"].Min, (int)sliders["Sharpness"].Max));
        Assert.Equal((FilterSettings.GammaMin, FilterSettings.GammaMax), (sliders["Gamma"].Min, sliders["Gamma"].Max));

        var xml = filter.ToString();
        foreach (var text in new[] { "BrightnessText", "ContrastText", "SaturationText", "TemperatureText", "SharpnessText", "GammaText" })
            Assert.Contains("Filters." + text, xml);           // nilai aktual tampil di samping tiap slider
        Assert.Contains("Filters.ResetCommand", xml);
        Assert.Contains("Cam_FilterReset", xml);
    }

    [Fact]
    public void Semua_teks_panel_baru_memakai_kunci_lokalisasi_dan_ada_di_kedua_bahasa()
    {
        var panels = new[] { PanelWith("Cam_Camera}"), PanelWith("Cam_Filter}") };
        var keys = panels.SelectMany(p => Regex.Matches(p.ToString(), @"\{loc:Loc (\w+)\}").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.Contains("Cam_FilterBrightness", keys);
        Assert.Contains("Cam_ZoomReset", keys);
        Assert.All(keys, k => Assert.Contains(k, IDCam.App.Localization.StringsId.Table.Keys));
        Assert.All(keys, k => Assert.Contains(k, IDCam.App.Localization.StringsEn.Table.Keys));
    }

    [Fact]
    public void Panel_baru_memakai_DynamicResource_tanpa_warna_atau_font_tetap()
    {
        foreach (var panel in new[] { PanelWith("Cam_Camera}"), PanelWith("Cam_Filter}") })
        {
            var xml = panel.ToString();
            Assert.DoesNotMatch(@"#[0-9A-Fa-f]{6,8}", xml);
            Assert.DoesNotContain("FontFamily=\"Segoe", xml);
        }
        var cameraXml = PanelWith("Cam_Camera}").ToString();
        Assert.Contains("DynamicResource WarnBrush", cameraXml);
    }

    [Fact]
    public void Panel_Filter_tidak_terpotong_label_berbagi_lebar_dan_nilai_punya_lebar_minimum()
    {
        var filter = PanelWith("Cam_Filter}");
        Assert.Contains("IsSharedSizeScope", filter.ToString());
        Assert.Equal(6, filter.Descendants(P + "ColumnDefinition").Count(c => (string?)c.Attribute("SharedSizeGroup") == "FilterLabel"));
        Assert.Equal(6, filter.Descendants(P + "ColumnDefinition").Count(c => (string?)c.Attribute("SharedSizeGroup") == "FilterValue"));
        Assert.All(filter.Descendants(P + "Slider"), s => Assert.Null(s.Attribute("Width")));   // slider mengikuti lebar panel (skala UI 80-120%)
    }
}
