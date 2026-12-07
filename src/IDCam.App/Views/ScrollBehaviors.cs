using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace IDCam.App.Views;

/// <summary>
/// Meneruskan mouse wheel/touchpad dari kontrol yang biasanya menelannya (ListBox segmen, ComboBox tertutup) ke ScrollViewer induk terdekat.
/// WPF menandai peristiwa wheel sebagai handled di ScrollViewer internal ListBox walau ListBox itu tidak bisa digulir, sehingga panel Kamera tidak
/// tergulir saat penunjuk berada di atas pilihan Belakang/Depan. Langkah gulir sama dengan bawaan WPF (<see cref="SystemParameters.WheelScrollLines"/> baris per putaran).
/// </summary>
public static class MouseWheelForwarding
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(MouseWheelForwarding), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue) element.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    /// <summary>Selisih (satuan ScrollViewer: piksel, atau item pada gulir logis) di bawah ini dianggap sudah di batas, agar galat floating point tidak membuat kontrol tampak masih bisa bergerak.</summary>
    private const double Epsilon = 0.5;

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject source) return;
        if (source is ComboBox { IsDropDownOpen: true }) return;   // daftar terbuka menggulir dirinya sendiri

        // 1) Kontrol itu sendiri (ScrollViewer internal ListBox) masih bisa bergerak ke arah wheel: biarkan ia menangani, tidak ada yang diteruskan.
        if (FindScrollViewerDescendant(source) is { } own && CanScroll(own, e.Delta)) return;

        // 2) Kontrol sudah di batas (atau tidak punya ruang gulir). Teruskan hanya bila induk masih bisa bergerak ke arah itu;
        //    bila tidak, jangan menelan event dan biarkan perilaku bawaan berjalan.
        var parent = FindScrollViewerAncestor(source);
        if (parent is null || !CanScroll(parent, e.Delta)) return;

        // Teruskan sebagai MouseWheel biasa ke ScrollViewer induk. Langkah, arah, dan penanganannya dikerjakan ScrollViewer sendiri, persis seperti bawaan WPF.
        // (Versi lama memanggil LineUp/LineDown berulang: ScrollContentPresenter menghitung dari offset terakhir yang sudah di-layout, sehingga pemanggilan
        // berulang dalam satu event tidak menumpuk dan langkahnya salah.) Event asli ditandai handled agar ScrollViewer internal ListBox tidak ikut menggulir.
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = parent
        });
    }

    /// <summary>
    /// True bila <paramref name="scroll"/> masih bisa bergerak vertikal ke arah wheel: Delta &gt; 0 = ke atas (butuh offset di atas nol),
    /// Delta &lt; 0 = ke bawah (butuh offset di bawah ScrollableHeight). Gulir vertikal yang dimatikan (Disabled) berarti tidak bisa bergerak.
    /// </summary>
    internal static bool CanScroll(ScrollViewer scroll, int delta)
    {
        if (delta == 0 || scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return false;
        var max = scroll.ScrollableHeight;
        if (!(max > Epsilon)) return false;   // juga menolak NaN
        return delta > 0 ? scroll.VerticalOffset > Epsilon : scroll.VerticalOffset < max - Epsilon;
    }

    /// <summary>ScrollViewer pertama di pohon visual anak (milik template kontrol itu sendiri). Aman untuk elemen non-visual: hasilnya null.</summary>
    internal static ScrollViewer? FindScrollViewerDescendant(DependencyObject start)
    {
        if (start is not (Visual or Visual3D)) return null;   // GetChildrenCount melempar untuk ContentElement dsb.
        var count = VisualTreeHelper.GetChildrenCount(start);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(start, i);
            if (child is ScrollViewer scroll) return scroll;
            if (FindScrollViewerDescendant(child) is { } found) return found;
        }
        return null;
    }

    internal static ScrollViewer? FindScrollViewerAncestor(DependencyObject start)
    {
        if (start is not (Visual or Visual3D)) return null;   // GetParent melempar untuk ContentElement dsb.
        for (var parent = VisualTreeHelper.GetParent(start); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer scroll) return scroll;
        return null;
    }
}
