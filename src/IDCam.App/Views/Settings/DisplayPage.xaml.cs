using System.Windows;
using System.Windows.Controls;

namespace IDCam.App.Views.Settings;

public partial class DisplayPage : UserControl
{
    private DateTime _popupClosedAtUtc = DateTime.MinValue;

    public DisplayPage() => InitializeComponent();

    // Murni logika tampilan: Popup StaysOpen=False menutup saat mouse-down, lalu Click akan membukanya lagi. Klik tepat setelah menutup diabaikan.
    private void OnColorButtonClick(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - _popupClosedAtUtc).TotalMilliseconds < 250) return;
        ColorPopup.IsOpen = true;
    }

    private void OnColorPopupClosed(object? sender, EventArgs e) => _popupClosedAtUtc = DateTime.UtcNow;
}
