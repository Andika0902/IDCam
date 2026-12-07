using System.Windows.Input;
using IDCam.App.Mvvm;
using IDCam.App.Services;

namespace IDCam.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public MainViewModel(CameraViewModel camera, ISettingsWindowService settingsWindow)
    {
        Camera = camera;
        OpenSettingsCommand = new RelayCommand(settingsWindow.Show);
    }

    public CameraViewModel Camera { get; }

    public ICommand OpenSettingsCommand { get; }
}
