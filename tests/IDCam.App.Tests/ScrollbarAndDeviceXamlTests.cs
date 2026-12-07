using System.IO;
using System.Xml.Linq;
using IDCam.App.Views;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>
/// Struktur XAML sebagai data (scrollbar auto-hide, slider Filter terkunci saat OFF, tombol Connect/Disconnect) dan perilaku forwarding mouse wheel pada
/// objek WPF nyata di thread STA. Animasi scrollbar sendiri (fade) tidak bisa dibuktikan oleh tes ini: itu butuh aplikasi berjalan.
/// </summary>
public class ScrollbarAndDeviceXamlTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement Controls() => XDocument.Load(Path.Combine(XamlFiles.Root, "Themes", "Controls.xaml")).Root!;
    private static XElement Camera() => XDocument.Load(Path.Combine(XamlFiles.Root, "Views", "CameraView.xaml")).Root!;
    private static XElement ScrollStyle() => Controls().Descendants(P + "Style").Single(s => (string?)s.Attribute(X + "Key") == "AutoHideScrollViewer");

    [Fact]
    public void Template_menyisakan_ruang_scrollbar_di_kolom_sendiri_dengan_jarak_agar_isi_tidak_tertutup()
    {
        var template = ScrollStyle().Descendants(P + "ControlTemplate").Single();
        var columns = template.Descendants(P + "ColumnDefinition").ToList();
        Assert.Equal("*", (string?)columns[0].Attribute("Width"));
        Assert.Equal("Auto", (string?)columns[1].Attribute("Width"));
        var presenter = template.Descendants(P + "ScrollContentPresenter").Single();
        var bar = template.Descendants(P + "ScrollBar").Single();
        Assert.Equal("0", (string?)presenter.Attribute("Grid.Column"));
        Assert.Equal("1", (string?)bar.Attribute("Grid.Column"));              // bukan menimpa isi (tidak ada overlay)
        var margin = (string)bar.Attribute("Margin")!;
        Assert.True(double.Parse(margin.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture) >= 4, "jarak isi-scrollbar minimal 4 px");
        Assert.Equal("PART_VerticalScrollBar", (string?)bar.Attribute(X + "Name"));
        Assert.Equal("PART_ScrollContentPresenter", (string?)presenter.Attribute(X + "Name"));
    }

    [Fact]
    public void Scrollbar_disembunyikan_lewat_Opacity_bukan_Visibility_sehingga_scroll_tetap_berfungsi()
    {
        var template = ScrollStyle().Descendants(P + "ControlTemplate").Single();
        var bar = template.Descendants(P + "ScrollBar").Single();
        Assert.Equal("0", (string?)bar.Attribute("Opacity"));
        Assert.Contains("ComputedVerticalScrollBarVisibility", (string)bar.Attribute("Visibility")!);   // tidak pernah dipaksa Collapsed/Hidden
        var animated = template.Descendants(P + "DoubleAnimation").Select(a => (string?)a.Attribute("Storyboard.TargetProperty")).Distinct().ToList();
        Assert.Equal(new[] { "Opacity" }, animated.ToArray());
        Assert.DoesNotContain("Visibility\"", template.Descendants(P + "Storyboard").Single(s => s.Descendants(P + "DoubleAnimation").Any(a => (string?)a.Attribute("To") == "0")).ToString());
    }

    [Fact]
    public void Muncul_saat_penunjuk_di_area_atau_ada_gulir_dan_hilang_tertunda_lewat_Storyboard()
    {
        var template = ScrollStyle().Descendants(P + "ControlTemplate").Single();
        // (a) penunjuk di area
        Assert.Contains(template.Descendants(P + "Trigger"), t => (string?)t.Attribute("Property") == "IsMouseOver" && t.Attribute("SourceName") is null);
        // (b) aktivitas gulir
        var scrolled = template.Descendants(P + "EventTrigger").Single();
        Assert.Equal("ScrollViewer.ScrollChanged", (string?)scrolled.Attribute("RoutedEvent"));
        // penahan aktivitas harus berhenti sendiri (Stop), bukan menahan Tag="True" selamanya (HoldEnd)
        var hold = scrolled.Descendants(P + "ObjectAnimationUsingKeyFrames").Single();
        Assert.Equal("Stop", (string?)hold.Attribute("FillBehavior"));
        // fade-out tertunda (BeginTime) dan fade-in cepat
        var fadeOut = template.Descendants(P + "DoubleAnimation").Single(a => (string?)a.Attribute("To") == "0");
        var fadeIn = template.Descendants(P + "DoubleAnimation").Single(a => (string?)a.Attribute("To") == "1");
        Assert.True(TimeSpan.Parse((string)fadeOut.Attribute("BeginTime")!) >= TimeSpan.FromMilliseconds(300));
        Assert.True(fadeIn.Attribute("BeginTime") is null);
    }

    [Theory]
    [InlineData("Cam_Camera}")]
    [InlineData("Cam_Filter}")]
    public void Panel_Kamera_dan_Filter_memakai_gaya_dan_tetap_hanya_gulir_vertikal(string panelKey)
    {
        var panel = Camera().Descendants(P + "Border").Single(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true && b.ToString().Contains(panelKey));
        var scroll = Assert.Single(panel.Descendants(P + "ScrollViewer"));
        Assert.Contains("AutoHideScrollViewer", (string)scroll.Attribute("Style")!);
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
    }

    [Fact]
    public void Kontrol_yang_menelan_wheel_meneruskannya()
    {
        var theme = File.ReadAllText(Path.Combine(XamlFiles.Root, "Themes", "Theme.xaml"));
        var controls = File.ReadAllText(Path.Combine(XamlFiles.Root, "Themes", "Controls.xaml"));
        Assert.Contains("MouseWheelForwarding.IsEnabled", theme);      // ListBox segmen Belakang/Depan
        Assert.Contains("MouseWheelForwarding.IsEnabled", controls);   // ComboBox
    }

    [Fact]
    public void Enam_slider_Filter_terikat_ke_AreControlsEnabled_dan_saklar_tidak()
    {
        var filter = Camera().Descendants(P + "Border").Single(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true && b.ToString().Contains("Cam_Filter}"));
        var sliders = filter.Descendants(P + "Slider").ToList();
        Assert.Equal(6, sliders.Count);
        Assert.All(sliders, s => Assert.Contains("Filters.AreControlsEnabled", (string)s.Attribute("IsEnabled")!));
        var toggle = Assert.Single(filter.Descendants(P + "CheckBox"));
        Assert.Null(toggle.Attribute("IsEnabled"));                     // saklar selalu bisa dipakai
    }

    [Fact]
    public void Panel_Device_punya_satu_tombol_koneksi_terikat_ke_Device_dan_tetap_ada_tombol_kamera()
    {
        var device = Camera().Descendants(P + "Border").Single(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true && b.ToString().Contains("Cam_DeviceCaption"));
        var buttons = device.Descendants(P + "Button").ToList();
        Assert.Equal(2, buttons.Count);
        var connection = buttons.Single(b => ((string?)b.Attribute("Command"))?.Contains("Device.Command") == true);
        Assert.Contains("Device.ButtonText", (string)connection.Attribute("Content")!);
        Assert.Contains("Device.IsEnabled", (string)connection.Attribute("IsEnabled")!);
        Assert.Null(connection.Attribute("Visibility"));                // selalu tampil: Connect atau Disconnect
        Assert.Contains("GhostButton", (string)connection.Attribute("Style")!);
        Assert.Contains(buttons, b => ((string?)b.Attribute("Command"))?.Contains("ToggleCommand") == true);
        Assert.Empty(device.Descendants(P + "ScrollViewer"));
    }

    [Fact]
    public void Lima_panel_dan_susunannya_tidak_berubah()
    {
        var panels = Camera().Descendants(P + "Border").Where(b => ((string?)b.Attribute("Style"))?.Contains("StaticResource Panel") == true).ToList();
        Assert.Equal(5, panels.Count);
        var order = new[] { "Cam_DeviceCaption", "Cam_Camera}", "Cam_Image}", "Cam_Filter}", "Cam_OpenSettingsAria" };
        for (var i = 0; i < order.Length; i++) Assert.Contains(order[i], panels[i].ToString());   // Settings paling kanan
    }

    // ---- perilaku nyata pada objek WPF (STA)

    private static T OnSta<T>(Func<T> body)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() => { try { result = body(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new AggregateException(error);
        return result;
    }

    private static (System.Windows.Controls.ScrollViewer Scroll, System.Windows.Controls.ListBox List) Layout()
    {
        var list = new System.Windows.Controls.ListBox { Height = 40 };
        MouseWheelForwarding.SetIsEnabled(list, true);
        var content = new System.Windows.Controls.StackPanel();
        content.Children.Add(list);
        content.Children.Add(new System.Windows.Controls.Border { Height = 400 });
        var scroll = new System.Windows.Controls.ScrollViewer { Height = 100, Width = 200, Content = content, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto };
        scroll.Measure(new System.Windows.Size(200, 100));
        scroll.Arrange(new System.Windows.Rect(0, 0, 200, 100));
        scroll.UpdateLayout();
        return (scroll, list);
    }

    /// <summary>ScrollViewer.VerticalOffset baru diperbarui pada pass layout berikutnya; di aplikasi nyata itu terjadi di antara dua input.</summary>
    private static double Offset(System.Windows.Controls.ScrollViewer scroll)
    {
        scroll.UpdateLayout();
        return scroll.VerticalOffset;
    }

    private static System.Windows.Input.MouseWheelEventArgs Wheel(int delta, System.Windows.UIElement source)
        => new(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = System.Windows.UIElement.PreviewMouseWheelEvent, Source = source };

    [Fact]
    public void Wheel_di_atas_ListBox_menggulir_ScrollViewer_induk()
    {
        var (offsetDown, handled) = OnSta(() =>
        {
            var (scroll, list) = Layout();
            var e = Wheel(-120, list);
            list.RaiseEvent(e);
            return (Offset(scroll), e.Handled);
        });
        Assert.True(offsetDown > 0);
        Assert.True(handled);
    }

    [Fact]
    public void Wheel_ke_atas_kembali_dan_tanpa_ruang_gulir_perilaku_bawaan_tidak_diganggu()
    {
        var back = OnSta(() =>
        {
            var (scroll, list) = Layout();
            list.RaiseEvent(Wheel(-120, list));
            var down = Offset(scroll);
            list.RaiseEvent(Wheel(120, list));
            return down - Offset(scroll);
        });
        Assert.True(back > 0);

        var handled = OnSta(() =>
        {
            var list = new System.Windows.Controls.ListBox { Height = 40 };
            MouseWheelForwarding.SetIsEnabled(list, true);
            var scroll = new System.Windows.Controls.ScrollViewer { Height = 100, Width = 200, Content = list };   // isi muat: tidak ada yang digulir
            scroll.Measure(new System.Windows.Size(200, 100));
            scroll.Arrange(new System.Windows.Rect(0, 0, 200, 100));
            var e = Wheel(-120, list);
            list.RaiseEvent(e);
            return e.Handled;
        });
        Assert.False(handled);
    }

    private static System.Windows.Input.MouseWheelEventArgs Bubble(int delta, System.Windows.UIElement source, bool handled = false)
        => new(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = System.Windows.UIElement.MouseWheelEvent, Source = source, Handled = handled };

    [Fact]
    public void Gulir_lewat_ListBox_sama_persis_dengan_gulir_bawaan_ScrollViewer()
    {
        var (viaList, native, scrollable) = OnSta(() =>
        {
            var (scroll, list) = Layout();
            list.RaiseEvent(Wheel(-120, list));
            var forwarded = Offset(scroll);

            var (plain, _) = Layout();
            plain.RaiseEvent(Bubble(-120, plain));
            return (forwarded, Offset(plain), plain.ScrollableHeight);
        });
        Assert.True(scrollable > 0);
        Assert.True(native > 0);
        Assert.Equal(native, viaList);   // satu langkah bawaan, bukan lebih kecil atau ganda
    }

    [Fact]
    public void Rute_penuh_dari_ScrollViewer_internal_ListBox_hanya_menggulir_induk_satu_kali()
    {
        var (viaFullRoute, native, previewHandled) = OnSta(() =>
        {
            var (scroll, list) = Layout();
            list.UpdateLayout();
            var inner = MouseWheelForwarding.FindScrollViewerDescendant(list);
            Assert.NotNull(inner);

            // Persis urutan InputManager: PreviewMouseWheel (tunnel), lalu MouseWheel (bubble) dengan Handled yang diwarisi dari Preview.
            var preview = Wheel(-120, inner!);
            inner!.RaiseEvent(preview);
            inner.RaiseEvent(Bubble(-120, inner, preview.Handled));
            var total = Offset(scroll);

            var (plain, _) = Layout();
            plain.RaiseEvent(Bubble(-120, plain));
            return (total, Offset(plain), preview.Handled);
        });
        Assert.True(previewHandled);
        Assert.Equal(native, viaFullRoute);
    }

    [Fact]
    public void Wheel_ke_atas_di_posisi_teratas_tetap_aman_dan_tidak_menggulir_negatif()
    {
        var offset = OnSta(() =>
        {
            var (scroll, list) = Layout();
            list.RaiseEvent(Wheel(120, list));
            return Offset(scroll);
        });
        Assert.Equal(0.0, offset);
    }

    [Fact]
    public void ListBox_yang_punya_ruang_gulir_sendiri_tidak_diteruskan()
    {
        var (handled, parentOffset) = OnSta(() =>
        {
            var (scroll, list) = Layout();
            list.ItemsSource = Enumerable.Range(1, 30).Select(i => $"Item {i}").ToList();
            scroll.UpdateLayout();
            var inner = MouseWheelForwarding.FindScrollViewerDescendant(list)!;
            Assert.True(inner.ScrollableHeight > 0);
            var e = Wheel(-120, list);
            list.RaiseEvent(e);
            return (e.Handled, Offset(scroll));
        });
        Assert.False(handled);
        Assert.Equal(0.0, parentOffset);
    }

    [Fact]
    public void ScrollViewer_induk_dengan_gulir_vertikal_dimatikan_tidak_menelan_wheel()
    {
        var handled = OnSta(() =>
        {
            var (scroll, list) = Layout();
            scroll.VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled;
            scroll.UpdateLayout();
            var e = Wheel(-120, list);
            list.RaiseEvent(e);
            return e.Handled;
        });
        Assert.False(handled);
    }

    [Fact]
    public void Event_yang_sudah_handled_tidak_diproses_lagi()
    {
        var offset = OnSta(() =>
        {
            var (scroll, list) = Layout();
            var e = Wheel(-120, list);
            e.Handled = true;
            list.RaiseEvent(e);
            return Offset(scroll);
        });
        Assert.Equal(0.0, offset);
    }

    // ---- logika batas atas/bawah ListBox (arah wheel menentukan siapa yang menggulir)

    private static (System.Windows.Controls.ScrollViewer Scroll, System.Windows.Controls.ListBox List, System.Windows.Controls.ScrollViewer Inner) ScrollingLayout(bool pixelScroll = false)
    {
        var (scroll, list) = Layout();
        if (pixelScroll) System.Windows.Controls.ScrollViewer.SetCanContentScroll(list, false);
        list.ItemsSource = Enumerable.Range(1, 30).Select(i => $"Item {i}").ToList();
        scroll.UpdateLayout();
        var inner = MouseWheelForwarding.FindScrollViewerDescendant(list)!;
        Assert.True(inner.ScrollableHeight > 1, "ListBox harus punya ruang gulir sendiri");
        Assert.True(scroll.ScrollableHeight > 1, "ScrollViewer induk harus punya ruang gulir");
        return (scroll, list, inner);
    }

    /// <summary>Urutan InputManager: PreviewMouseWheel (tunnel) lalu MouseWheel (bubble) dengan Handled yang diwarisi dari Preview. Mengembalikan Handled milik Preview.</summary>
    private static bool FullRoute(System.Windows.Controls.ScrollViewer inner, int delta)
    {
        var preview = Wheel(delta, inner);
        inner.RaiseEvent(preview);
        inner.RaiseEvent(Bubble(delta, inner, preview.Handled));
        return preview.Handled;
    }

    private static void MoveTo(System.Windows.Controls.ScrollViewer scroll, double offset)
    {
        scroll.ScrollToVerticalOffset(offset);
        scroll.UpdateLayout();
    }

    [Fact]
    public void ListBox_di_posisi_teratas_wheel_ke_atas_menggulir_induk()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            MoveTo(scroll, 100);
            var before = Offset(scroll);
            var handled = FullRoute(inner, 120);
            return (handled, Parent: Offset(scroll), Own: Offset(inner), before);
        });
        Assert.True(r.handled);
        Assert.True(r.Parent < r.before);
        Assert.Equal(0.0, r.Own);
    }

    [Fact]
    public void ListBox_di_posisi_teratas_wheel_ke_bawah_menggulir_ListBox()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            var handled = FullRoute(inner, -120);
            return (handled, Parent: Offset(scroll), Own: Offset(inner));
        });
        Assert.False(r.handled);        // tidak diteruskan: ListBox menanganinya sendiri pada fase bubble
        Assert.True(r.Own > 0);
        Assert.Equal(0.0, r.Parent);
    }

    [Fact]
    public void ListBox_di_posisi_terbawah_wheel_ke_bawah_menggulir_induk()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            inner.ScrollToBottom();
            inner.UpdateLayout();
            var ownBefore = Offset(inner);
            var handled = FullRoute(inner, -120);
            return (handled, Parent: Offset(scroll), Own: Offset(inner), ownBefore, Max: inner.ScrollableHeight);
        });
        Assert.True(r.ownBefore >= r.Max - 0.5, "prasyarat: ListBox harus di batas bawah");
        Assert.True(r.handled);
        Assert.True(r.Parent > 0);
        Assert.Equal(r.ownBefore, r.Own);
    }

    [Fact]
    public void ListBox_di_posisi_terbawah_wheel_ke_atas_menggulir_ListBox()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            MoveTo(scroll, 100);
            inner.ScrollToBottom();
            inner.UpdateLayout();
            var ownBefore = Offset(inner);
            var parentBefore = Offset(scroll);
            var handled = FullRoute(inner, 120);
            return (handled, Parent: Offset(scroll), Own: Offset(inner), ownBefore, parentBefore);
        });
        Assert.False(r.handled);
        Assert.True(r.Own < r.ownBefore);
        Assert.Equal(r.parentBefore, r.Parent);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(-120)]
    public void ListBox_di_posisi_tengah_wheel_dua_arah_tetap_ditangani_ListBox(int delta)
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            MoveTo(scroll, 100);
            MoveTo(inner, Math.Floor(inner.ScrollableHeight / 2));
            var ownBefore = Offset(inner);
            var parentBefore = Offset(scroll);
            var handled = FullRoute(inner, delta);
            return (handled, Parent: Offset(scroll), Own: Offset(inner), ownBefore, parentBefore, Max: inner.ScrollableHeight);
        });
        Assert.True(r.ownBefore > 1 && r.ownBefore < r.Max - 1, "prasyarat: ListBox harus di tengah");
        Assert.False(r.handled);
        Assert.NotEqual(r.ownBefore, r.Own);
        Assert.Equal(r.parentBefore, r.Parent);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(-120)]
    public void Kedua_ScrollViewer_tanpa_ruang_gulir_event_tidak_ditelan(int delta)
    {
        var handled = OnSta(() =>
        {
            var list = new System.Windows.Controls.ListBox { Height = 60, ItemsSource = new[] { "a" } };
            MouseWheelForwarding.SetIsEnabled(list, true);
            var scroll = new System.Windows.Controls.ScrollViewer { Height = 100, Width = 200, Content = list };
            scroll.Measure(new System.Windows.Size(200, 100));
            scroll.Arrange(new System.Windows.Rect(0, 0, 200, 100));
            scroll.UpdateLayout();
            var inner = MouseWheelForwarding.FindScrollViewerDescendant(list)!;
            return FullRoute(inner, delta);
        });
        Assert.False(handled);
    }

    [Fact]
    public void Induk_di_batas_pada_arah_wheel_dan_ListBox_juga_di_batas_event_tidak_ditelan()
    {
        var handled = OnSta(() =>
        {
            var (_, _, inner) = ScrollingLayout();
            // ListBox di batas atas dan induk di batas atas: wheel ke atas tidak punya tujuan.
            return FullRoute(inner, 120);
        });
        Assert.False(handled);
    }

    [Fact]
    public void Penerusan_ke_induk_terjadi_tepat_satu_kali_dan_sebesar_langkah_bawaan()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout();
            inner.ScrollToBottom();
            inner.UpdateLayout();
            var forwarded = 0;

            scroll.AddHandler(
                System.Windows.UIElement.MouseWheelEvent,
                new System.Windows.Input.MouseWheelEventHandler((_, e) =>
                {
                    if (ReferenceEquals(e.Source, scroll))
                        forwarded++;
                }),
                handledEventsToo: true);
            FullRoute(inner, -120);
            var viaList = Offset(scroll);

            var (plain, _) = Layout();
            plain.RaiseEvent(Bubble(-120, plain));
            return (forwarded, viaList, native: Offset(plain),
                ownAtBottom: inner.VerticalOffset >= inner.ScrollableHeight - 0.5);
        });
        Assert.True(r.ownAtBottom);
        Assert.Equal(1, r.forwarded);
        Assert.True(r.native > 0);
        Assert.Equal(r.native, r.viaList);
    }

    [Fact]
    public void Sisa_gulir_di_bawah_epsilon_dianggap_sudah_di_batas_sehingga_induk_menggulir()
    {
        var r = OnSta(() =>
        {
            var (scroll, _, inner) = ScrollingLayout(pixelScroll: true);   // gulir piksel: offset bisa pecahan
            MoveTo(inner, inner.ScrollableHeight - 0.1);
            var remaining = inner.ScrollableHeight - inner.VerticalOffset;
            var handled = FullRoute(inner, -120);
            return (handled, remaining, Parent: Offset(scroll));
        });
        Assert.InRange(r.remaining, 0.0001, 0.5);
        Assert.True(r.handled);
        Assert.True(r.Parent > 0);
    }

    [Fact]
    public void Pencarian_ScrollViewer_aman_untuk_elemen_non_visual_dan_tanpa_induk()
    {
        var r = OnSta(() =>
        {
            var run = new System.Windows.Documents.Run("teks");   // ContentElement: bukan Visual
            var lonely = new System.Windows.Controls.ListBox();    // tanpa induk dan tanpa template yang diterapkan
            return (
                MouseWheelForwarding.FindScrollViewerDescendant(run),
                MouseWheelForwarding.FindScrollViewerAncestor(run),
                MouseWheelForwarding.FindScrollViewerDescendant(lonely),
                MouseWheelForwarding.FindScrollViewerAncestor(lonely));
        });
        Assert.Null(r.Item1);
        Assert.Null(r.Item2);
        Assert.Null(r.Item3);
        Assert.Null(r.Item4);
    }
}
