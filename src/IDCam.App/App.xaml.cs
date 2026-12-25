using System.Windows;
using System.Windows.Threading;
using IDCam.Adb;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using IDCam.Infrastructure;
using IDCam.Infrastructure.Logging;
using IDCam.Streaming;
using IDCam.VirtualCamera;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Core;

namespace IDCam.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private ILogger<App>? _logger;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalHandlers();

        try
        {
            var services = new ServiceCollection();
            services.AddIdCamInfrastructure(new AppPaths());
            services.AddIdCamAdb();
            services.AddIdCamStreaming();
            services.AddIdCamVirtualCamera();

            services.AddSingleton<IDCam.App.Services.IAppearanceService, IDCam.App.Services.AppearanceService>();
            services.AddSingleton<IDCam.App.Services.IUpdateService, IDCam.App.Services.GitHubUpdateService>();
            services.AddSingleton<CameraViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<IDCam.App.Services.ISettingsWindowService, IDCam.App.Services.SettingsWindowService>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();

            _services = services.BuildServiceProvider();
            _logger = _services.GetRequiredService<ILogger<App>>();

            var settings = _services.GetRequiredService<ISettingsService>();
            await settings.LoadAsync();
            LoggingSetup.ApplyVerbosity(_services.GetRequiredService<LoggingLevelSwitch>(), settings.Current.LogVerbosity);
            _logger.LogInformation("IDCam dimulai.");

            // Tema, bahasa, dan skala diterapkan sebelum jendela dibuat, lalu mengikuti setiap perubahan pengaturan yang disimpan.
            var appearance = _services.GetRequiredService<IDCam.App.Services.IAppearanceService>();
            appearance.Apply(settings.Current);
            settings.Changed += (_, s) => appearance.Apply(s);

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
            _services.GetRequiredService<IDeviceMonitor>().Start();
            // Pemeriksaan otomatis hanya membaca metadata rilis. Pengunduhan dan pemasangan tetap dimulai pengguna dari halaman About.
            _ = _services.GetRequiredService<SettingsViewModel>().CheckForUpdatesAsync();

            // Perangkat "IDCam Virtual Camera" harus terlihat oleh Windows dan aplikasi lain sejak IDCam dibuka, bukan baru setelah ponsel tersambung.
            if (settings.Current.VirtualCameraEnabled) _ = EnsureVirtualCameraDeviceAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogCritical(ex, "Gagal memulai aplikasi.");
            MessageBox.Show($"{IDCam.App.Localization.Loc.Get("App_StartFailed")}\n\n{IDCam.App.Localization.Loc.Translate(ex.Message)}", "IDCam", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>Memastikan kamera virtual sudah terdaftar pada cakupan instalasinya. Tidak meminta UAC saat startup; kegagalan dicatat tanpa menghentikan aplikasi.</summary>
    private async Task EnsureVirtualCameraDeviceAsync()
    {
        try
        {
            var driver = _services?.GetService<IVirtualCameraDriver>();
            if (driver is null) return;
            var result = await Task.Run(() => driver.EnsureRegisteredAsync()).ConfigureAwait(false);
            if (result.Success) _logger?.LogInformation("Perangkat kamera virtual siap: {Detail}", result.Detail);
            else _logger?.LogWarning("Perangkat kamera virtual belum terdaftar saat startup: {Detail}", result.Detail);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Pendaftaran perangkat kamera virtual saat startup gagal.");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.LogInformation("IDCam ditutup.");
        // Simpan perubahan filter yang masih menunggu jeda debounce, supaya nilai terakhir tidak hilang saat aplikasi ditutup.
        // Menunggu juga penyimpanan yang sudah berjalan; layanan baru ditutup di bawah, setelah ini selesai atau kehabisan waktu (dilaporkan, bukan diam-diam).
        try
        {
            var flush = _services?.GetService<CameraViewModel>()?.FlushPendingAsync();
            if (flush is not null && !flush.Wait(TimeSpan.FromSeconds(5)))
                _logger?.LogWarning("Penyimpanan pengaturan terakhir belum selesai setelah 5 detik; layanan tetap ditutup.");
        }
        catch (Exception ex) { _logger?.LogWarning(ex, "Pengaturan filter terakhir tidak sempat tersimpan saat keluar."); }
        // Hentikan streaming lebih dulu agar server di ponsel, adb forward, dan proses decoder tidak tertinggal.
        try { _services?.GetService<ICameraStreamer>()?.StopAsync().Wait(TimeSpan.FromSeconds(8)); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Streaming tidak berhenti bersih saat keluar."); }
        try { _services?.GetService<IVirtualCameraService>()?.StopAsync().Wait(TimeSpan.FromSeconds(4)); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Kamera virtual tidak berhenti bersih saat keluar."); }
        try { _services?.GetService<IDeviceMonitor>()?.StopAsync().Wait(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Monitor perangkat tidak berhenti bersih."); }
        (_services?.GetService<Serilog.ILogger>() as IDisposable)?.Dispose();
        // CameraStreamer hanya IAsyncDisposable: ServiceProvider.Dispose() sinkron akan melempar exception untuknya.
        try { _services?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Layanan tidak ditutup bersih."); }
        base.OnExit(e);
    }

    private void RegisterGlobalHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _logger?.LogCritical(args.ExceptionObject as Exception, "Exception tidak tertangani (terminating={Terminating}).", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _logger?.LogError(args.Exception, "Task exception tidak teramati.");
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.LogError(e.Exception, "Exception tidak tertangani pada UI thread.");
        MessageBox.Show(IDCam.App.Localization.Loc.Get("App_Unexpected"), "IDCam", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
