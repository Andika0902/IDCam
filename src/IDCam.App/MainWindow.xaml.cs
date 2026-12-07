using System.Windows;
using IDCam.App.ViewModels;
using IDCam.App.Views;

namespace IDCam.App;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        IDCam.App.Services.UiScaleHost.Attach(this);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this);
    }
}
