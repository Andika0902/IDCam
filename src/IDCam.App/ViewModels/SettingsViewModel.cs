using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Application = System.Windows.Application;
using IDCam.Adb;
using IDCam.Adb.Process;
using System.Windows.Media;
using IDCam.App.Localization;
using IDCam.App.Mvvm;
using IDCam.App.Services;
using IDCam.Core.Settings;
using IDCam.Infrastructure;
using IDCam.Infrastructure.Logging;
using IDCam.Streaming;
using IDCam.Streaming.Decoding;
using IDCam.VirtualCamera;
using Microsoft.Extensions.Logging;
using Serilog.Core;

namespace IDCam.App.ViewModels;

public sealed record CreditItem(string Name, string License);

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly LoggingLevelSwitch _levelSwitch;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IWifiConnectionService _wifi;
    private readonly IDeviceMonitor _monitor;
    private readonly IAdbLocator _adbLocator;
    private readonly IFfmpegLocator _ffmpegLocator;
    private readonly IProcessRunner _runner;
    private readonly UiDispatcher _ui = new();
    private readonly CancellationTokenSource _cts = new();

    // Draf: berubah saat pengguna mengedit, baru disimpan lewat "Simpan perubahan". Menutup jendela tanpa menyimpan membuangnya (OnOpened).
    private LogVerbosity _verbosity;
    private StreamResolution _resolution;
    private int _frameRate;
    private bool _showStreamInfo;
    private bool _showCompositionGrid;
    private bool _showConnectionIndicator;
    private ThemeMode _themeMode;
    private PreviewAspect _previewAspect;
    private bool _allowAspectCropFallback;
    private AppLanguage _language;
    private int _uiScalePercent;
    private string _overlayColor = AppSettings.DefaultOverlayColor;
    private string _overlayColorText = AppSettings.DefaultOverlayColor;
    private string _savedQuality = string.Empty;
    private SettingsPage _selectedPage = SettingsPage.Quality;
    private bool _aboutRefreshing;
    private string _statusRaw = string.Empty;   // teks dasar (Indonesia); diterjemahkan saat dibaca agar ikut berganti bahasa
    private bool _statusIsError;
    private readonly IAppearanceService _appearance;
    private readonly IVirtualCameraService _vcam;
    private readonly IUpdateService _updateService;
    private UpdateRelease? _updateRelease;
    private string _updateStatusKey = "Update_Checking";
    private string _updateVersion = string.Empty;
    private bool _updateChecking;
    private bool _updateDownloading;
    private bool _vcamEnabled;
    private string _driverRaw = "Vcam_DriverChecking";
    private bool _driverIsError;
    private bool _driverBusy;

    // Koneksi Wi-Fi
    private string _pairAddress = string.Empty;
    private string _pairCode = string.Empty;
    private string _connectAddress = string.Empty;
    private string _pairingRaw = Loc.Base("Conn_PairingNotYet");
    private bool _pairingIsError;
    private string _connectionRaw = Loc.Base("Conn_NoOperation");
    private bool _connectionIsError;
    private bool _isBusy;
    private WifiStatusView? _lastWifiView;
    private string _wifiMode = "-";
    private string _wifiIp = "-";
    private string _wifiPort = "-";
    private string _adbStatusRaw = "Memeriksa ADB…";
    private bool _canDisconnectWifi;
    private UsbStatusView _usbStatus = new("Conn_UsbStChecking", null, false);

    public SettingsViewModel(ISettingsService settings, LoggingLevelSwitch levelSwitch, AppPaths paths,
        IWifiConnectionService wifi, IDeviceMonitor monitor, IAdbLocator adbLocator, IFfmpegLocator ffmpegLocator, IProcessRunner runner,
        IAppearanceService appearance, IVirtualCameraService virtualCamera, IUpdateService updateService, ILogger<SettingsViewModel> logger)
    {
        _appearance = appearance;
        _vcam = virtualCamera;
        _updateService = updateService;
        _adbLocator = adbLocator;
        _ffmpegLocator = ffmpegLocator;
        _runner = runner;
        _settings = settings;
        _levelSwitch = levelSwitch;
        _wifi = wifi;
        _monitor = monitor;
        _logger = logger;
        DataFolder = paths.Root;

        var asm = Assembly.GetExecutingAssembly();
        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? asm.GetName().Version?.ToString() ?? "0.1.0";
        Version = version.Split('+')[0];

        VerbosityChoices = new ObservableCollection<Choice<LogVerbosity>>
        {
            Choice<LogVerbosity>.Localized("Verb_Warning", LogVerbosity.Warning),
            Choice<LogVerbosity>.Localized("Verb_Normal", LogVerbosity.Information),
            Choice<LogVerbosity>.Localized("Verb_Debug", LogVerbosity.Debug)
        };
        ThemeChoices = new ObservableCollection<Choice<ThemeMode>>
        {
            Choice<ThemeMode>.Localized("Theme_Dark", ThemeMode.Dark),
            Choice<ThemeMode>.Localized("Theme_Light", ThemeMode.Light),
            Choice<ThemeMode>.Localized("Theme_System", ThemeMode.System)
        };
        AspectChoices = new ObservableCollection<Choice<PreviewAspect>>
        {
            Choice<PreviewAspect>.Localized("Aspect_1x1", PreviewAspect.Ratio1x1),
            Choice<PreviewAspect>.Localized("Aspect_4x3", PreviewAspect.Ratio4x3),
            Choice<PreviewAspect>.Localized("Aspect_16x9", PreviewAspect.Ratio16x9),
            Choice<PreviewAspect>.Localized("Aspect_Native", PreviewAspect.Native)
        };
        // Hanya bahasa yang resource terjemahannya lengkap (StringsId dan StringsEn). Nama bahasa memakai nama aslinya sendiri.
        LanguageChoices = new ObservableCollection<Choice<AppLanguage>>
        {
            new("Indonesia", AppLanguage.Indonesian),
            new("English", AppLanguage.English)
        };
        OverlayColorChoices = new ObservableCollection<ColorChoice>(OverlayColors.Presets.Select(hex => new ColorChoice(hex)));

        NavItems = new ObservableCollection<NavItem>
        {
            new("Nav_Quality", SettingsPage.Quality, "\uE714"),
            new("Nav_VirtualCamera", SettingsPage.VirtualCamera, "\uE722"),
            new("Nav_Display", SettingsPage.Display, "\uE7F4"),
            new("Nav_Connection", SettingsPage.Connection, "\uE71B"),
            new("Nav_About", SettingsPage.About, "\uE946")
        };
        ResolutionChoices = new ObservableCollection<Choice<StreamResolution>>(
            Enum.GetValues<StreamResolution>().Select(r => new Choice<StreamResolution>(r.ToLabel(), r, SizeText(r))));
        FrameRateChoices = new ObservableCollection<Choice<int>>(
            AppSettings.AllowedFrameRates.Select(f => new Choice<int>($"{f} FPS", f)));
        InstallDriverCommand = new AsyncRelayCommand(InstallDriverAsync, OnDriverError);
        UninstallDriverCommand = new AsyncRelayCommand(UninstallDriverAsync, OnDriverError);
        Components = new ObservableCollection<ComponentStatus>
        {
            new("About_Adb"), new("About_Scrcpy"), new("About_Ffmpeg")
        };
        Credits = new ObservableCollection<CreditItem>(BuildCredits());
        Loc.LanguageChanged += OnLanguageChanged;

        SaveCommand = new AsyncRelayCommand(SaveAsync, OnError);
        ResetCommand = new AsyncRelayCommand(ResetAsync, OnError);
        PairCommand = new AsyncRelayCommand(PairAsync, OnWifiError);
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, OnWifiError);
        DisconnectWifiCommand = new AsyncRelayCommand(DisconnectWifiAsync, OnWifiError);
        CheckForUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, OnUpdateError);
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, OnUpdateError);

        _settings.Changed += (_, s) => LoadFrom(s);
        LoadFrom(_settings.Current);

        _monitor.Changed += (_, snapshot) => _ui.Post(() => ApplySnapshot(snapshot));
        ApplySnapshot(_monitor.Current);
    }

    public ObservableCollection<Choice<LogVerbosity>> VerbosityChoices { get; }

    public ObservableCollection<NavItem> NavItems { get; }
    public ObservableCollection<Choice<StreamResolution>> ResolutionChoices { get; }
    public ObservableCollection<Choice<int>> FrameRateChoices { get; }
    public ObservableCollection<ComponentStatus> Components { get; }

    // ---- Kamera virtual ----
    public bool VirtualCameraEnabled { get => _vcamEnabled; set => SetProperty(ref _vcamEnabled, value); }
    public string DriverStatusText => Loc.Get(_driverRaw);
    public bool DriverIsError { get => _driverIsError; private set => SetProperty(ref _driverIsError, value); }
    public bool IsDriverIdle => !_driverBusy;
    public ICommand InstallDriverCommand { get; }
    public ICommand UninstallDriverCommand { get; }

    private void RefreshDriverStatus()
    {
        var state = _vcam.CheckDriver();
        SetDriver(state switch
        {
            DriverState.Registered => "Vcam_DriverOk",
            DriverState.NotRegistered => "Vcam_DriverNotInstalled",
            _ => "Vcam_DriverFilesMissing"
        }, state == DriverState.FilesMissing);
    }

    private void SetDriver(string key, bool isError)
    {
        _driverRaw = key;
        DriverIsError = isError;
        OnPropertyChanged(nameof(DriverStatusText));
    }

    private void SetDriverBusy(bool busy)
    {
        _driverBusy = busy;
        OnPropertyChanged(nameof(IsDriverIdle));
    }

    private async Task InstallDriverAsync()
    {
        if (_driverBusy) return;
        SetDriverBusy(true);
        try
        {
            SetDriver("Vcam_DriverInstalling", false);
            var result = await _vcam.InstallDriverAsync(_cts.Token);
            if (!result.Success) _logger.LogWarning("Pemasangan driver kamera virtual gagal: {Detail}", result.Detail);
            RefreshDriverStatus();
            if (!result.Success && _vcam.CheckDriver() != DriverState.FilesMissing) SetDriver("Vcam_ErrInstall", true);
        }
        finally { SetDriverBusy(false); }
    }

    private async Task UninstallDriverAsync()
    {
        if (_driverBusy) return;
        SetDriverBusy(true);
        try
        {
            var result = await _vcam.UninstallDriverAsync(_cts.Token);
            if (!result.Success) _logger.LogWarning("Pelepasan driver kamera virtual gagal: {Detail}", result.Detail);
            RefreshDriverStatus();
        }
        finally { SetDriverBusy(false); }
    }

    private void OnDriverError(Exception ex)
    {
        _logger.LogError(ex, "Operasi driver kamera virtual gagal tak terduga.");
        SetDriverBusy(false);
        SetDriver("Vcam_ErrInstall", true);
    }

    public LogVerbosity Verbosity { get => _verbosity; set => SetProperty(ref _verbosity, value); }
    public StreamResolution Resolution { get => _resolution; set => SetProperty(ref _resolution, value); }
    public int FrameRate { get => _frameRate; set => SetProperty(ref _frameRate, value); }
    public bool ShowStreamInfo { get => _showStreamInfo; set => SetProperty(ref _showStreamInfo, value); }
    public bool ShowCompositionGrid { get => _showCompositionGrid; set => SetProperty(ref _showCompositionGrid, value); }
    public bool ShowConnectionIndicator { get => _showConnectionIndicator; set => SetProperty(ref _showConnectionIndicator, value); }
    public PreviewAspect PreviewAspect { get => _previewAspect; set => SetProperty(ref _previewAspect, value); }
    public bool AllowAspectCropFallback { get => _allowAspectCropFallback; set => SetProperty(ref _allowAspectCropFallback, value); }
    public AppLanguage Language { get => _language; set => SetProperty(ref _language, value); }

    public ObservableCollection<Choice<ThemeMode>> ThemeChoices { get; }
    public ObservableCollection<Choice<PreviewAspect>> AspectChoices { get; }
    public ObservableCollection<Choice<AppLanguage>> LanguageChoices { get; }
    public ObservableCollection<ColorChoice> OverlayColorChoices { get; }

    /// <summary>Draf tema. Mengubahnya langsung memperlihatkan tema itu di seluruh aplikasi; tidak disimpan sebelum "Simpan perubahan", dan dikembalikan saat jendela ditutup tanpa menyimpan.</summary>
    public ThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            if (!SetProperty(ref _themeMode, value)) return;
            _appearance.PreviewTheme(value);
        }
    }

    /// <summary>Draf Skala UI 0-100 (50 = 1,00x). Baru diterapkan saat disimpan, agar jendela Pengaturan tidak berubah ukuran saat slider digeser.</summary>
    public int UiScalePercent
    {
        get => _uiScalePercent;
        set
        {
            if (!SetProperty(ref _uiScalePercent, Math.Clamp(value, UiScale.MinPercent, UiScale.MaxPercent))) return;
            OnPropertyChanged(nameof(UiScaleText));
            OnPropertyChanged(nameof(UiScaleTip));
        }
    }
    public string UiScaleText => $"{_uiScalePercent}%";
    public string UiScaleTip => Loc.Get("Display_UiScaleTip", UiScale.ToFactor(_uiScalePercent));

    /// <summary>Warna hamparan dalam bentuk baku #RRGGBB (selalu valid).</summary>
    public string OverlayColor
    {
        get => _overlayColor;
        set
        {
            if (!OverlayColors.TryNormalize(value, out var hex) || !SetProperty(ref _overlayColor, hex)) return;
            OnPropertyChanged(nameof(OverlayBrush));
            _overlayColorText = hex;
            OnPropertyChanged(nameof(OverlayColorText));
            OnPropertyChanged(nameof(OverlayColorTextIsInvalid));
        }
    }

    /// <summary>Isian heksa manual. Hanya nilai valid yang mengubah <see cref="OverlayColor"/>; nilai tidak valid ditandai tanpa menimpa warna terakhir.</summary>
    public string OverlayColorText
    {
        get => _overlayColorText;
        set
        {
            if (!SetProperty(ref _overlayColorText, value)) return;
            OnPropertyChanged(nameof(OverlayColorTextIsInvalid));
            if (!OverlayColors.TryNormalize(value, out var hex) || hex == _overlayColor) return;
            _overlayColor = hex;
            OnPropertyChanged(nameof(OverlayColor));
            OnPropertyChanged(nameof(OverlayBrush));
        }
    }
    public bool OverlayColorTextIsInvalid => !OverlayColors.TryNormalize(_overlayColorText, out _);
    public Brush OverlayBrush => OverlayColors.ToBrush(_overlayColor);

    /// <summary>Konfigurasi kualitas yang tersimpan (dipakai saat kamera dinyalakan berikutnya), bukan draf yang sedang diedit.</summary>
    public string SavedQuality { get => _savedQuality; private set => SetProperty(ref _savedQuality, value); }

    public SettingsPage SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (!SetProperty(ref _selectedPage, value)) return;
            OnPropertyChanged(nameof(IsQualityPage));
            OnPropertyChanged(nameof(IsVirtualCameraPage));
            OnPropertyChanged(nameof(IsDisplayPage));
            OnPropertyChanged(nameof(IsConnectionPage));
            OnPropertyChanged(nameof(IsAboutPage));
        }
    }
    public bool IsQualityPage => _selectedPage == SettingsPage.Quality;
    public bool IsVirtualCameraPage => _selectedPage == SettingsPage.VirtualCamera;
    public bool IsDisplayPage => _selectedPage == SettingsPage.Display;
    public bool IsConnectionPage => _selectedPage == SettingsPage.Connection;
    public bool IsAboutPage => _selectedPage == SettingsPage.About;

    public string Status => Loc.Translate(_statusRaw);
    public bool StatusIsError { get => _statusIsError; private set => SetProperty(ref _statusIsError, value); }

    public string Version { get; }
    public string VersionText => Loc.Get("About_Version", Version);
    public string UpdateStatusText => Loc.Get(_updateStatusKey, _updateVersion);
    public string? UpdateReleaseUrl => _updateRelease?.ReleaseUrl;
    public bool IsUpdateAvailable => _updateRelease is not null && _updateRelease.Version > ParseVersion(Version);
    public bool CanInstallUpdate => IsUpdateAvailable && _updateRelease?.InstallerUri is not null &&
        (_updateRelease.InstallerSha256 is not null || _updateRelease.ChecksumUri is not null) && !_updateDownloading;
    public bool IsUpdateIdle => !_updateChecking && !_updateDownloading;
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public string DataFolder { get; }

    public ObservableCollection<CreditItem> Credits { get; }

    private static IEnumerable<CreditItem> BuildCredits() => new[]
    {
        new CreditItem(Loc.Get("About_CreditDotNet"), "MIT"),
        new CreditItem("Microsoft.Extensions.* (DI, Logging)", "MIT"),
        new CreditItem("Serilog, Serilog.Extensions.Logging, Serilog.Sinks.File", "Apache-2.0"),
        new CreditItem("scrcpy-server (Genymobile)", "Apache-2.0"),
        new CreditItem(Loc.Get("About_CreditFfmpeg"), Loc.Get("About_LicenseFfmpeg")),
    };

    /// <summary>Dipanggil di UI thread saat bahasa berganti: menyegarkan teks yang dibangun di ViewModel (bukan yang lewat binding Loc).</summary>
    private void OnLanguageChanged()
    {
        Credits.Clear();
        foreach (var credit in BuildCredits()) Credits.Add(credit);
        foreach (var name in new[]
                 {
                     nameof(Status), nameof(DriverStatusText), nameof(VersionText), nameof(UiScaleTip), nameof(PairingStatus), nameof(ConnectionStatus),
                     nameof(WifiMode), nameof(WifiIp), nameof(AdbStatusText), nameof(UsbStatusText), nameof(UpdateStatusText), nameof(UpdateReleaseUrl)
                 })
            OnPropertyChanged(name);
    }

    public ICommand SaveCommand { get; }
    public ICommand ResetCommand { get; }

    // ---- Koneksi Wi-Fi: isian ----
    public string PairAddress { get => _pairAddress; set => SetProperty(ref _pairAddress, value); }
    public string PairCode { get => _pairCode; set => SetProperty(ref _pairCode, value); }
    public string ConnectAddress { get => _connectAddress; set => SetProperty(ref _connectAddress, value); }

    // ---- Koneksi Wi-Fi: status ----
    public string WifiMode { get => Loc.Translate(_wifiMode); private set => SetProperty(ref _wifiMode, value); }
    public string WifiIp { get => Loc.Translate(_wifiIp); private set => SetProperty(ref _wifiIp, value); }
    public string WifiPort { get => _wifiPort; private set => SetProperty(ref _wifiPort, value); }
    public string AdbStatusText { get => Loc.Translate(_adbStatusRaw); private set => SetProperty(ref _adbStatusRaw, value); }
    public string UsbStatusText => _usbStatus.Arg is null ? Loc.Get(_usbStatus.Key) : Loc.Get(_usbStatus.Key, _usbStatus.Arg);
    public bool UsbStatusIsOk => _usbStatus.IsOk;
    public bool CanDisconnectWifi { get => _canDisconnectWifi; private set => SetProperty(ref _canDisconnectWifi, value); }
    public string PairingStatus { get => Loc.Translate(_pairingRaw); private set => SetProperty(ref _pairingRaw, value); }
    public bool PairingIsError { get => _pairingIsError; private set => SetProperty(ref _pairingIsError, value); }
    public string ConnectionStatus { get => Loc.Translate(_connectionRaw); private set => SetProperty(ref _connectionRaw, value); }
    public bool ConnectionIsError { get => _connectionIsError; private set => SetProperty(ref _connectionIsError, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !_isBusy;

    public ICommand PairCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectWifiCommand { get; }

    /// <summary>Checks the public GitHub latest release. Called once at startup and on demand in About.</summary>
    public async Task CheckForUpdatesAsync()
    {
        if (_updateChecking || _cts.IsCancellationRequested) return;
        _updateChecking = true;
        OnPropertyChanged(nameof(IsUpdateIdle));
        try
        {
            SetUpdateStatus("Update_Checking");
            var release = await _updateService.GetLatestAsync(_cts.Token);
            _updateRelease = release;
            _updateVersion = release.TagName;
            if (!IsUpdateAvailable)
                SetUpdateStatus("Update_UpToDate");
            else
                SetUpdateStatus(release.InstallerUri is not null && (release.InstallerSha256 is not null || release.ChecksumUri is not null) ? "Update_Available" : "Update_AvailableManual");
            OnPropertyChanged(nameof(IsUpdateAvailable));
            OnPropertyChanged(nameof(CanInstallUpdate));
            OnPropertyChanged(nameof(UpdateReleaseUrl));
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pemeriksaan pembaruan GitHub gagal.");
            _updateRelease = null;
            SetUpdateStatus("Update_CheckFailed");
            OnPropertyChanged(nameof(IsUpdateAvailable));
            OnPropertyChanged(nameof(CanInstallUpdate));
            OnPropertyChanged(nameof(UpdateReleaseUrl));
        }
        finally
        {
            _updateChecking = false;
            OnPropertyChanged(nameof(IsUpdateIdle));
        }
    }

    private async Task InstallUpdateAsync()
    {
        var release = _updateRelease;
        if (release is null || !CanInstallUpdate) return;
        _updateDownloading = true;
        OnPropertyChanged(nameof(CanInstallUpdate));
        OnPropertyChanged(nameof(IsUpdateIdle));
        try
        {
            SetUpdateStatus("Update_Downloading");
            var installerPath = await _updateService.DownloadAndVerifyInstallerAsync(release, _cts.Token);
            SetUpdateStatus("Update_Launching");
            var installerProcess = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(installerPath)!
            });
            if (installerProcess is null) throw new InvalidOperationException("Windows tidak berhasil memulai installer.");
            Application.Current.Shutdown();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetUpdateStatus("Update_Cancelled");
        }
        finally
        {
            _updateDownloading = false;
            OnPropertyChanged(nameof(CanInstallUpdate));
            OnPropertyChanged(nameof(IsUpdateIdle));
        }
    }

    private void OnUpdateError(Exception ex)
    {
        _logger.LogError(ex, "Gagal mengunduh atau menjalankan pembaruan IDCam.");
        SetUpdateStatus("Update_InstallFailed");
    }

    private void SetUpdateStatus(string key)
    {
        _updateStatusKey = key;
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    private Version ParseVersion(string value) => System.Version.TryParse(value, out var parsed) ? parsed : new System.Version(0, 0);

    // ---- Koneksi Wi-Fi: aksi ----

    private async Task PairAsync()
    {
        if (!AdbEndpoint.TryParse(PairAddress, out var endpoint))
        {
            SetPairing(Loc.Base("Conn_PairAddrInvalid"), true);
            return;
        }
        if (!AdbInput.IsValidPairingCode(PairCode))
        {
            SetPairing(Loc.Base("Conn_PairCodeInvalid"), true);
            return;
        }

        var code = PairCode;
        PairCode = string.Empty;   // kode sekali pakai: tidak disimpan di UI lebih lama dari perlu
        var result = await RunWifiAsync(progress => _wifi.PairAndConnectAsync(endpoint, code, progress, _cts.Token));
        if (result is { NeedsManualPort: true } && endpoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            ConnectAddress = endpoint.Address + ":";   // IP sudah terisi; pengguna cukup menambahkan port koneksi
    }

    private async Task ConnectAsync()
    {
        if (!AdbEndpoint.TryParse(ConnectAddress, out var endpoint))
        {
            SetConnection(Loc.Base("Conn_ConnectAddrInvalid"), true);
            return;
        }
        await RunWifiAsync(progress => _wifi.ConnectAsync(endpoint, progress, _cts.Token));
    }

    private Task DisconnectWifiAsync() => RunWifiAsync(progress => _wifi.DisconnectAsync(progress, _cts.Token));

    private async Task<WifiResult?> RunWifiAsync(Func<IProgress<WifiProgress>, Task<WifiResult>> operation)
    {
        if (IsBusy) return null;
        IsBusy = true;
        var finished = false;   // setelah hasil akhir ditetapkan, laporan progres yang terlambat tidak boleh menimpanya
        try
        {
            // Laporan tahap dikirim berurutan ke UI thread lewat dispatcher yang sama dengan pembaruan lain (bukan Progress<T>,
            // yang tidak menjamin urutan terhadap kelanjutan await).
            var progress = new UiProgress(_ui, p => { if (!Volatile.Read(ref finished)) OnProgress(p); });
            var result = await operation(progress);
            Volatile.Write(ref finished, true);
            SetConnection(result.Message, !result.Success);
            return result;
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref finished, true);
            SetConnection(Loc.Base("Conn_Cancelled"), true);
            return null;
        }
        finally
        {
            Volatile.Write(ref finished, true);
            IsBusy = false;
        }
    }

    private sealed class UiProgress : IProgress<WifiProgress>
    {
        private readonly UiDispatcher _ui;
        private readonly Action<WifiProgress> _handler;
        public UiProgress(UiDispatcher ui, Action<WifiProgress> handler) { _ui = ui; _handler = handler; }
        public void Report(WifiProgress value) => _ui.Post(() => _handler(value));
    }

    private void OnProgress(WifiProgress p)
    {
        var isError = p.Status == WifiStageStatus.Failed;
        if (p.Stage == WifiStage.Pairing) SetPairing(p.Message, isError);
        else SetConnection(p.Message, isError);
    }

    private void ApplySnapshot(DeviceSnapshot snapshot)
    {
        ApplyUsb(snapshot);
        ApplyWifi(snapshot);
    }

    private void ApplyUsb(DeviceSnapshot snapshot)
    {
        var view = UsbStatusPresenter.Present(snapshot);
        if (view == _usbStatus) return;
        _usbStatus = view;
        OnPropertyChanged(nameof(UsbStatusText));
        OnPropertyChanged(nameof(UsbStatusIsOk));
    }

    private void ApplyWifi(DeviceSnapshot snapshot)
    {
        var view = WifiStatusPresenter.Present(snapshot);
        if (view == _lastWifiView) return;     // tidak ada perubahan: jangan menyentuh properti
        _lastWifiView = view;
        WifiMode = view.ConnectionMode;
        WifiIp = view.IpAddress;
        WifiPort = view.Port;
        AdbStatusText = view.AdbStatus;
        CanDisconnectWifi = view.CanDisconnect;
    }

    private void OnWifiError(Exception ex)
    {
        _logger.LogError(ex, "Operasi koneksi Wi-Fi gagal tak terduga.");
        SetConnection(Loc.Base("Conn_Unexpected"), true);
        IsBusy = false;
    }

    private void SetPairing(string message, bool isError) { PairingIsError = isError; PairingStatus = message; }
    private void SetConnection(string message, bool isError) { ConnectionIsError = isError; ConnectionStatus = message; }

    // ---- Pengaturan umum ----

    private async Task SaveAsync()
    {
        var saved = await _settings.SaveAsync(_settings.Current with
        {
            LogVerbosity = Verbosity,
            DefaultResolution = Resolution,
            DefaultFrameRate = FrameRate,
            ShowStreamInfo = ShowStreamInfo,
            ShowCompositionGrid = ShowCompositionGrid,
            ShowConnectionIndicator = ShowConnectionIndicator,
            OverlayColor = OverlayColor,
            ThemeMode = ThemeMode,
            PreviewAspect = PreviewAspect,
            AllowAspectCropFallback = AllowAspectCropFallback,
            UiScalePercent = UiScalePercent,
            Language = Language,
            VirtualCameraEnabled = VirtualCameraEnabled
        });
        LoggingSetup.ApplyVerbosity(_levelSwitch, saved.LogVerbosity);
        SetStatus(Loc.Base("Status_Saved"), false);
    }

    private async Task ResetAsync()
    {
        var saved = await _settings.ResetAsync();
        LoggingSetup.ApplyVerbosity(_levelSwitch, saved.LogVerbosity);
        SetStatus(Loc.Base("Status_Reset"), false);
    }

    private void LoadFrom(AppSettings s)
    {
        Verbosity = s.LogVerbosity;
        Resolution = s.DefaultResolution;
        FrameRate = s.DefaultFrameRate;
        ShowStreamInfo = s.ShowStreamInfo;
        ShowCompositionGrid = s.ShowCompositionGrid;
        ShowConnectionIndicator = s.ShowConnectionIndicator;
        PreviewAspect = s.PreviewAspect;
        AllowAspectCropFallback = s.AllowAspectCropFallback;
        Language = s.Language;
        VirtualCameraEnabled = s.VirtualCameraEnabled;
        UiScalePercent = s.UiScalePercent;
        OverlayColor = s.OverlayColor;
        // Tema diisi lewat field, bukan properti: memuat nilai tersimpan tidak boleh memicu pratinjau (dan LoadFrom bisa dipanggil dari thread latar).
        if (_themeMode != s.ThemeMode)
        {
            _themeMode = s.ThemeMode;
            OnPropertyChanged(nameof(ThemeMode));
        }
        SavedQuality = $"{s.DefaultResolution.ToLabel()} ({SizeText(s.DefaultResolution)}), {s.DefaultFrameRate} FPS";
    }

    private static string SizeText(StreamResolution r)
    {
        var (w, h) = r.ToSize();
        return $"{w}x{h}";
    }

    /// <summary>Dipanggil setiap jendela dibuka: membuang draf lama, menghapus status lama, dan menyegarkan info komponen.</summary>
    public void OnOpened()
    {
        LoadFrom(_settings.Current);
        SetStatus(string.Empty, false);
        if (!_driverBusy) RefreshDriverStatus();
        _ = RefreshAboutAsync();
    }

    /// <summary>Dipanggil saat jendela Pengaturan ditutup. Membuang draf dan mengembalikan tema ke yang tersimpan bila pratinjau belum disimpan.</summary>
    public void OnClosed()
    {
        var saved = _settings.Current;
        LoadFrom(saved);
        _appearance.PreviewTheme(saved.ThemeMode);
    }

    private async Task RefreshAboutAsync()
    {
        if (_aboutRefreshing) return;
        _aboutRefreshing = true;
        try
        {
            var adb = Components[0];
            var scrcpy = Components[1];
            var ffmpeg = Components[2];
            adb.Set(ComponentState.Checking);
            ffmpeg.Set(ComponentState.Checking);

            var serverExists = File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy", ScrcpyConstants.ServerFileName));
            if (serverExists) scrcpy.Set(ComponentState.Installed, ScrcpyConstants.Version);
            else scrcpy.Set(ComponentState.Missing);

            var adbResult = await ReadToolVersionAsync(_adbLocator.Locate(), "version", @"version\s+(\S+)");
            adb.Set(adbResult.State, adbResult.Version);
            var ffmpegResult = await ReadToolVersionAsync(_ffmpegLocator.Locate(), "-version", @"version\s+(\S+)");
            ffmpeg.Set(ffmpegResult.State, ffmpegResult.Version);
        }
        catch (OperationCanceledException) { /* aplikasi ditutup */ }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gagal menyegarkan informasi komponen.");
        }
        finally
        {
            _aboutRefreshing = false;
        }
    }

    /// <summary>Menjalankan "alat --version" sebentar (tanpa shell, ada timeout) untuk membaca nomor versi. Gagal baca bukan galat: alat tetap dianggap terpasang.</summary>
    private async Task<(ComponentState State, string? Version)> ReadToolVersionAsync(string? path, string argument, string pattern)
    {
        if (path is null) return (ComponentState.Missing, null);
        try
        {
            var result = await _runner.RunAsync(path, new[] { argument }, TimeSpan.FromSeconds(5), null, _cts.Token);
            var match = result.TimedOut ? Match.Empty : Regex.Match(result.StdOut, pattern);
            return match.Success ? (ComponentState.Installed, match.Groups[1].Value) : (ComponentState.Installed, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Versi {Path} tidak terbaca.", path);
            return (ComponentState.Installed, null);
        }
    }

    private void OnError(Exception ex)
    {
        _logger.LogError(ex, "Gagal menyimpan pengaturan.");
        SetStatus(Loc.Base("Status_SaveFailed"), true);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        _statusRaw = message;
        OnPropertyChanged(nameof(Status));
    }

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        _cts.Cancel();
        _cts.Dispose();
    }
}
