using System.Diagnostics;
using System.Windows.Navigation;
using System.Windows.Controls;

namespace IDCam.App.Views.Settings;

public partial class AboutPage : UserControl
{
    public AboutPage() => InitializeComponent();

    private void OnReleaseLinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        if (e.Uri.Scheme == Uri.UriSchemeHttps && string.Equals(e.Uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
