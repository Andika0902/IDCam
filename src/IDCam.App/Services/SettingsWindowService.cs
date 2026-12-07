using System.Windows;
using IDCam.App.ViewModels;
using IDCam.App.Views;

namespace IDCam.App.Services;

/// <summary>Membuka jendela Pengaturan. Dipisahkan dari MainViewModel agar ViewModel tidak mengenal Window.</summary>
public interface ISettingsWindowService
{
    void Show();
}

/// <summary>
/// Jendela Pengaturan pop-out bergaya OBS: modal terhadap jendela utama (yang tetap di belakang dan tidak disentuh), satu instance.
/// Menampilkan atau menutupnya tidak menyentuh sesi streaming; preview tetap berjalan karena pompa pesan UI tetap hidup.
/// </summary>
public sealed class SettingsWindowService : ISettingsWindowService
{
    private readonly SettingsViewModel _viewModel;
    private SettingsWindow? _window;

    public SettingsWindowService(SettingsViewModel viewModel) => _viewModel = viewModel;

    public void Show()
    {
        if (_window is not null)
        {
            _window.Activate();
            return;
        }

        _viewModel.OnOpened();   // buang perubahan yang belum disimpan dari pembukaan sebelumnya
        var window = new SettingsWindow { DataContext = _viewModel };
        if (Application.Current?.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
        window.Closed += (_, _) =>
        {
            _window = null;
            _viewModel.OnClosed();   // tema yang hanya dipratinjau dikembalikan ke yang tersimpan
        };
        _window = window;
        window.ShowDialog();
    }
}
