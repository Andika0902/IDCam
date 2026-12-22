using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using IDCam.Adb;
using System.Windows.Media;
using System.Windows.Threading;
using IDCam.App.Localization;
using IDCam.App.Mvvm;
using IDCam.App.Preview;
using IDCam.Core.Settings;
using IDCam.Streaming;
using IDCam.Streaming.Processing;
using IDCam.VirtualCamera;
using Microsoft.Extensions.Logging;

namespace IDCam.App.ViewModels;

/// <summary>
/// Layar utama. Tidak ada daftar atau pemilih perangkat: pemilihan otomatis dilakukan <see cref="IDeviceMonitor"/>,
/// ViewModel hanya menampilkan satu <see cref="DeviceStatusView"/> dan memperbarui properti yang nilainya benar-benar berubah.
/// </summary>
public sealed class CameraViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IDeviceMonitor _monitor;
    private readonly IDeviceConnectionService _connection;
    private readonly ICameraStreamer _streamer;
    private readonly PreviewSurface _preview;
    private readonly FramePipeline _pipeline;
    private readonly LatestFrameFanOut _frameFanOut;
    private readonly IVirtualCameraService _vcam;
    private readonly ILogger<CameraViewModel> _logger;
    private readonly UiDispatcher _ui = new();
    private bool _loading;
    private int _pendingSaves;
    private readonly List<Task> _cameraSaves = new();   // penyimpanan pilihan kamera yang sedang berjalan (dijaga kunci itu sendiri)

    private CameraFacing _camera;
    private StreamResolution _resolution;
    private int _frameRate;
    private int _rotation;
    private bool _mirror;
    private bool _vcamEnabled = true;
    private VirtualCameraStatus _vcamStatus = VirtualCameraStatus.Off;

    private DeviceStatusView? _lastView;
    private string? _activeSerial;
    private string _deviceTitle = DeviceStatusPresenter.NoDeviceTitle;
    private string _deviceSubtitle = DeviceStatusPresenter.NoDeviceSubtitle;
    private string _statusText = "Memeriksa adb…";
    private string _statusHint = string.Empty;
    private DeviceStatusKind _statusKind = DeviceStatusKind.Neutral;
    private string _notice = string.Empty;
    private FilterSettings _latestFilters = FilterSettings.Default;   // nilai filter terbaru yang harus tersimpan (dibaca di dalam kunci penyimpanan)
    private FilterSettings _knownFilters = FilterSettings.Default;     // bagian Filters pada pengaturan terakhir yang sudah dimuat

    private string? _targetSerial;              // perangkat yang siap dipakai streaming (null bila tidak ada)
    private StreamStatus _streamStatus = StreamStatus.Idle;
    private CancellationTokenSource? _startCts;
    private CancellationTokenSource? _switchCts;   // dipakai bersama semua pergantian kamera yang sedang berjalan/antre (hanya UI thread)
    private int _switchesInFlight;
    private ImageSource? _previewSource;
    private bool _showStreamInfo = true;
    private bool _showGrid;
    private bool _showConnectionIndicator = true;
    private PreviewAspect _previewAspect = PreviewAspect.Ratio16x9;
    private bool _allowAspectCropFallback;
    private string _overlayColor = AppSettings.DefaultOverlayColor;
    private string _streamInfoText = string.Empty;
    private int _activeFrameRate;               // fps yang dipakai sesi yang sedang berjalan (bukan pilihan terbaru di Pengaturan)
    private long _lastFanOutReportTick;
    private int _fanOutLogQueued;
    private int _lastPipelineWidth, _lastPipelineHeight;

    public CameraViewModel(ISettingsService settings, IDeviceMonitor monitor, IDeviceConnectionService connection, ICameraStreamer streamer, IVirtualCameraService virtualCamera, ILogger<CameraViewModel> logger)
    {
        _settings = settings;
        _monitor = monitor;
        _connection = connection;
        _streamer = streamer;
        _vcam = virtualCamera;
        _logger = logger;

        _preview = new PreviewSurface(Dispatcher.CurrentDispatcher);
        _preview.SourceChanged += source => PreviewSource = source;
        // Android -> scrcpy -> decoder -> FramePipeline (zoom digital + filter, nol biaya bila netral atau Filter OFF) -> PreviewSurface.
        // Gambar yang sama (sudah melewati zoom digital dan filter) dikirim ke preview dan ke kamera virtual; rotasi dan cermin diterapkan oleh masing-masing.
        _frameFanOut = new LatestFrameFanOut(_preview.OnFrame, _vcam.Submit);
        _pipeline = new FramePipeline(OnPipelineFrame, logger: _logger);
        _streamer.FrameReady += _pipeline.Submit;
        // Setelah decoder sesi lama benar-benar berhenti (stop, ganti kamera, restart, putus), gambar yang masih tertahan di pipeline dibuang dan preview
        // dikosongkan, sehingga gambar lama tidak muncul di sesi berikutnya. Berjalan di thread latar: Reset aman dipanggil dari mana pun.
        _streamer.SessionClosed += (_, _) => { _pipeline.Reset(); _frameFanOut.Reset(); _preview.Clear(); };
        Filters = new FilterViewModel(filters => _pipeline.Filters = filters, PersistFiltersAsync, applyEnabled: on => _pipeline.FiltersEnabled = on);
        Controls = new CameraControlsViewModel(_streamer, _pipeline, _logger);
        _streamer.StatusChanged += (_, status) => _ui.Post(() => ApplyStream(status));
        _vcam.StatusChanged += (_, status) => _ui.Post(() => ApplyVirtualCamera(status));

        CameraChoices = new ObservableCollection<Choice<CameraFacing>>
        {
            Choice<CameraFacing>.Localized("Cam_Back", CameraFacing.Back), Choice<CameraFacing>.Localized("Cam_Front", CameraFacing.Front)
        };
        RotationChoices = new ObservableCollection<Choice<int>>(
            AppSettings.AllowedRotations.Select(r => new Choice<int>($"{r}°", r)));
        ToggleCommand = new RelayCommand(Toggle);
        Device = new DeviceControlViewModel(_connection, StopForDisconnectAsync, message => Notice = message, _logger);

        // Changed dipicu di thread latar (setelah await penyimpanan); LoadFrom menyentuh status UI, jadi dipindahkan ke UI thread.
        Loc.LanguageChanged += OnLanguageChanged;
        _settings.Changed += (_, s) => { if (Volatile.Read(ref _pendingSaves) == 0) _ui.Post(() => LoadFrom(s)); };
        LoadFrom(_settings.Current);

        // Satu jalur saja: monitor -> UI thread (antrean FIFO) -> Apply. Berlangganan dulu, baru baca keadaan saat ini.
        _monitor.Changed += (_, snapshot) => _ui.Post(() => Apply(snapshot));
        Apply(_monitor.Current);
    }

    public ObservableCollection<Choice<CameraFacing>> CameraChoices { get; }
    public ObservableCollection<Choice<int>> RotationChoices { get; }

    /// <summary>Panel Filter (kecerahan, kontras, saturasi, suhu, ketajaman, gamma).</summary>
    public FilterViewModel Filters { get; }

    /// <summary>Senter dan zoom pada panel Kamera.</summary>
    public CameraControlsViewModel Controls { get; }

    public CameraFacing Camera { get => _camera; set { if (SetProperty(ref _camera, value)) { Persist(); SwitchCameraIfStreaming(); } } }
    public StreamResolution Resolution { get => _resolution; set { if (SetProperty(ref _resolution, value)) { NoteRestartNeeded(); Persist(); } } }
    public int FrameRate { get => _frameRate; set { if (SetProperty(ref _frameRate, value)) { NoteRestartNeeded(); Persist(); } } }
    public int Rotation { get => _rotation; set { if (SetProperty(ref _rotation, value)) { _vcam.SetTransform(_rotation, _mirror); Persist(); } } }
    public bool Mirror { get => _mirror; set { if (SetProperty(ref _mirror, value)) { OnPropertyChanged(nameof(MirrorScale)); _vcam.SetTransform(_rotation, _mirror); Persist(); } } }

    /// <summary>Pencerminan preview: ScaleX -1 membalik gambar. Rotasi dan cermin berlaku seketika tanpa memulai ulang sesi.</summary>
    public double MirrorScale => _mirror ? -1 : 1;

    /// <summary>Tombol Connect/Disconnect di panel Perangkat.</summary>
    public DeviceControlViewModel Device { get; }

    public ICommand ToggleCommand { get; }

    // ---- Streaming ----

    public ImageSource? PreviewSource { get => _previewSource; private set { if (SetProperty(ref _previewSource, value)) OnPropertyChanged(nameof(PreviewAspectRatio)); } }
    /// <summary>Kamera menyala dari sisi UI. Termasuk saat berganti kamera (Switching), agar preview dan tombol tidak berkedip menjadi "mati".</summary>
    public bool IsStreaming => _streamStatus.IsCameraOn;
    public bool IsPreviewVisible => IsStreaming;

    /// <summary>Hamparan "Live Camera (1080p, 60 FPS)": hanya saat gambar tampil dan dinyalakan di Pengaturan, Tampilan.</summary>
    public bool IsStreamInfoVisible => IsStreaming && _showStreamInfo;
    public bool IsGridVisible => IsStreaming && _showGrid;
    public bool IsConnectionIndicatorVisible => IsStreaming && _showConnectionIndicator;

    private double FullAspectRatio => _streamStatus.DisplaySize is { Width: > 0, Height: > 0 } size
        ? (double)size.Width / size.Height : 20.0 / 9.0;

    /// <summary>FULL mengikuti rasio layar ponsel dalam orientasi lanskap.</summary>
    public double PreviewAspectRatio
    {
        get
        {
            return _previewAspect == PreviewAspect.Native ? FullAspectRatio : _previewAspect.ToRatio();
        }
    }

    /// <summary>Warna teks info dan indikator, serta garis grid (dengan sedikit transparansi), dari pengaturan Warna Hamparan.</summary>
    public Brush OverlayBrush => OverlayColors.ToBrush(_overlayColor);
    public Brush OverlayGridBrush => OverlayColors.ToBrush(_overlayColor, 0.7);
    public string StreamInfoText { get => _streamInfoText; private set => SetProperty(ref _streamInfoText, value); }
    public bool IsStatusVisible => !IsStreaming;
    public bool IsToggleEnabled => _streamStatus.State switch
    {
        StreamState.Streaming or StreamState.Switching or StreamState.Starting => true,   // Starting: tombol berfungsi sebagai Batalkan
        StreamState.Stopping => false,
        _ => _targetSerial is not null
    };
    public string ToggleText => _streamStatus.State switch
    {
        StreamState.Streaming or StreamState.Switching => Loc.Get("Cam_ToggleOff"),
        StreamState.Starting => Loc.Get("Cam_ToggleCancel"),
        StreamState.Stopping => Loc.Get("Cam_ToggleStopping"),
        _ => Loc.Get("Cam_ToggleOn")
    };

    /// <summary>Teks area preview: pesan sesi saat memulai/menghentikan, selain itu status perangkat.</summary>
    public string PreviewStatusText => Loc.Translate(_streamStatus.State is StreamState.Starting or StreamState.Stopping ? _streamStatus.Message : _statusText);
    public string PreviewStatusHint => _streamStatus.State is StreamState.Starting or StreamState.Stopping ? string.Empty : Loc.Translate(_statusHint);

    private void Toggle()
    {
        switch (_streamStatus.State)
        {
            case StreamState.Starting:
                _startCts?.Cancel();
                break;
            case StreamState.Switching:
                _switchCts?.Cancel();   // lepaskan pergantian yang menggantung agar Stop tidak menunggu sampai selesai
                _ = StopStreamAsync();
                break;
            case StreamState.Streaming:
                _ = StopStreamAsync();
                break;
            case StreamState.Idle or StreamState.Failed:
                if (_targetSerial is not null) _ = StartStreamAsync(_targetSerial);
                break;
        }
    }

    private async Task StartStreamAsync(string serial)
    {
        Notice = string.Empty;
        _startCts = new CancellationTokenSource();
        var token = _startCts.Token;
        _activeFrameRate = _frameRate;
        try
        {
            await _streamer.StartAsync(new CameraStreamRequest(serial, _camera, _resolution, _frameRate)
            {
                PreviewMaxWidth = PreviewWidthForVirtualCamera(),
                Aspect = _previewAspect,
                AllowAspectCropFallback = _allowAspectCropFallback
            }, token);
        }
        catch (OperationCanceledException) { /* dibatalkan pengguna */ }
        catch (StreamingException ex) { Notice = ex.Message; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Streaming gagal dimulai karena galat tak terduga.");
            Notice = Loc.Base("Cam_ErrStart");
        }
        finally
        {
            _startCts?.Dispose();
            _startCts = null;
        }
    }

    /// <summary>Memilih kamera lain saat kamera menyala = ganti kamera seketika (restart sesi internal oleh streamer). Resolusi dan fps tidak ikut berubah.</summary>
    private void SwitchCameraIfStreaming()
    {
        if (_loading || !IsStreaming) return;
        _ = SwitchCameraAsync(_camera);
    }

    private async Task SwitchCameraAsync(CameraFacing camera)
    {
        Notice = string.Empty;
        var cts = _switchCts ??= new CancellationTokenSource();
        _switchesInFlight++;
        try
        {
            await _streamer.SwitchCameraAsync(camera, cts.Token);
        }
        catch (OperationCanceledException) { /* dibatalkan: pengguna mematikan kamera */ }
        catch (StreamingException ex) { Notice = ex.Message; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pergantian kamera gagal karena galat tak terduga.");
            Notice = Loc.Base("Cam_ErrSwitch");
        }
        finally
        {
            if (--_switchesInFlight == 0)
            {
                _switchCts?.Dispose();
                _switchCts = null;
            }
        }
    }

    private async Task StopStreamAsync()
    {
        try { await _streamer.StopAsync(); }
        catch (Exception ex) { _logger.LogError(ex, "Gagal menghentikan streaming."); }
    }

    private void ApplyStream(StreamStatus status)
    {
        var wasStreaming = IsStreaming;
        _streamStatus = status;
        OnPropertyChanged(nameof(PreviewAspectRatio));
        if (wasStreaming && !IsStreaming) _preview.Clear();
        if (status.State == StreamState.Failed) Notice = status.Message;
        if (status.State == StreamState.Streaming && status.AspectFallback)
            Notice = Loc.Base(_previewAspect == PreviewAspect.Native ? "Display_FullCropActive" : "Display_AspectFallbackActive");
        else if (status.State == StreamState.Streaming && status.DisplaySizeEstimated)
            Notice = Loc.Base("Display_FullEstimated");
        if (status.State == StreamState.Streaming && status.Source is { } source) StreamInfoText = BuildStreamInfo(source);   // Switching mempertahankan teks lama

        Controls.SetStreaming(IsStreaming);
        UpdateVirtualCamera(status);
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(IsPreviewVisible));
        OnPropertyChanged(nameof(IsStreamInfoVisible));
        OnPropertyChanged(nameof(IsGridVisible));
        OnPropertyChanged(nameof(IsConnectionIndicatorVisible));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsToggleEnabled));
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(PreviewStatusText));
        OnPropertyChanged(nameof(PreviewStatusHint));
    }

    // ---- Kamera virtual ----

    /// <summary>Gambar dari FramePipeline disalin sekali lalu dikirim melalui slot bounded terpisah ke preview dan kamera virtual.</summary>
    private void OnPipelineFrame(ReadOnlySpan<byte> bgra, int width, int height)
    {
        Volatile.Write(ref _lastPipelineWidth, width);
        Volatile.Write(ref _lastPipelineHeight, height);
        _frameFanOut.Submit(bgra, width, height);
        QueueFanOutReportIfDue();
    }

    private void QueueFanOutReportIfDue()
    {
        if (!_logger.IsEnabled(LogLevel.Information)) return;
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastFanOutReportTick);
        if (now - last < Stopwatch.Frequency * 5L
            || Interlocked.CompareExchange(ref _lastFanOutReportTick, now, last) != last
            || Interlocked.CompareExchange(ref _fanOutLogQueued, 1, 0) != 0) return;

        var values = (_logger, _frameFanOut.Submitted, _frameFanOut.Dropped, _frameFanOut.Replaced,
            _frameFanOut.CopyAverageMs, _frameFanOut.CopyMaxMs, Volatile.Read(ref _lastPipelineWidth), Volatile.Read(ref _lastPipelineHeight),
            _preview.Drawn, _preview.Skipped,
            _preview.BufferCopyAverageMs, _preview.BufferCopyMaxMs, _preview.WritePixelsAverageMs, _preview.WritePixelsMaxMs, this);
        if (!ThreadPool.QueueUserWorkItem(static state =>
        {
            var v = ((ILogger<CameraViewModel> Logger, long Submitted, long Dropped, long Replaced,
                double FanOutCopyAvgMs, double FanOutCopyMaxMs, int PreviewWidth, int PreviewHeight,
                long PreviewDrawn, long PreviewSkipped,
                double PreviewCopyAvgMs, double PreviewCopyMaxMs, double WritePixelsAvgMs, double WritePixelsMaxMs,
                CameraViewModel ViewModel))state!;
            try
            {
                v.Logger.LogInformation("Preview/fan-out per tahap: preview {Width}x{Height}, fan-out submitted/dropped/replaced={Submitted}/{Dropped}/{Replaced}, fan-out copy avg/max={FanOutCopyAvgMs:F2}/{FanOutCopyMaxMs:F2} ms, preview buffer copy avg/max={PreviewCopyAvgMs:F2}/{PreviewCopyMaxMs:F2} ms, WritePixels avg/max={WritePixelsAvgMs:F2}/{WritePixelsMaxMs:F2} ms, drawn/skipped={PreviewDrawn}/{PreviewSkipped}",
                    v.PreviewWidth, v.PreviewHeight, v.Submitted, v.Dropped, v.Replaced, v.FanOutCopyAvgMs, v.FanOutCopyMaxMs,
                    v.PreviewCopyAvgMs, v.PreviewCopyMaxMs,
                    v.WritePixelsAvgMs, v.WritePixelsMaxMs, v.PreviewDrawn, v.PreviewSkipped);
            }
            finally { Volatile.Write(ref v.ViewModel._fanOutLogQueued, 0); }
        }, values))
            Volatile.Write(ref _fanOutLogQueued, 0);
    }

    /// <summary>Decoder mengikuti lebar Streaming Quality aktif agar Virtual Camera menerima frame pada resolusi sumber.</summary>
    private int PreviewWidthForVirtualCamera() => _vcamEnabled ? Math.Max(1280, _resolution.ToSize().Width) : 1280;

    /// <summary>Kamera virtual mengikuti status streaming: menyala bersama permulaan kamera, mati bersamaan dengan berhentinya kamera.</summary>
    private void UpdateVirtualCamera(StreamStatus status)
    {
        switch (status.State)
        {
            case StreamState.Starting:
            case StreamState.Streaming:
                if (_vcamEnabled)
                {
                    var (w, h) = _resolution.ToSize();
                    if (_previewAspect == PreviewAspect.Ratio4x3)
                        w = h * 4 / 3;
                    else if (_previewAspect == PreviewAspect.Ratio1x1)
                        w = h;
                    else if (_previewAspect == PreviewAspect.Native)
                    {
                        (w, h) = PreviewAspectExtensions.FullSize(h, FullAspectRatio);
                    }
                    _ = _vcam.StartAsync(new VirtualCameraOptions(w, h, _frameRate, _rotation, _mirror)
                    {
                        CropToCanvas = true
                    });
                }
                else
                {
                    _ = _vcam.StopAsync();
                }
                break;
            case StreamState.Idle:
            case StreamState.Failed:
                _ = _vcam.StopAsync();
                break;
        }
    }

    /// <summary>
    /// Menerapkan Streaming Quality yang baru ke sesi aktif. Sesi lama ditutup penuh sebelum sesi baru
    /// dimulai, sehingga streamer dan Virtual Camera menerima ukuran/FPS yang sama.
    /// </summary>
    private async Task RestartStreamForQualityAsync(string serial)
    {
        try
        {
            await _streamer.StopAsync().ConfigureAwait(true);
            if (!string.Equals(_targetSerial, serial, StringComparison.Ordinal)) return;
            await StartStreamAsync(serial).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Streaming gagal dimulai ulang setelah perubahan Streaming Quality.");
            Notice = Loc.Base("Cam_ErrStart");
        }
    }

    private void ApplyVirtualCamera(VirtualCameraStatus status)
    {
        _vcamStatus = status;
        OnPropertyChanged(nameof(VirtualCameraText));
        OnPropertyChanged(nameof(IsVirtualCameraFailed));
        OnPropertyChanged(nameof(IsVirtualCameraTextVisible));
    }

    public bool IsVirtualCameraFailed => _vcamStatus.State == VirtualCameraState.Failed;
    public bool IsVirtualCameraTextVisible => !string.IsNullOrEmpty(VirtualCameraText);

    /// <summary>Satu baris status di bawah tombol kamera. Kosong bila kamera virtual tidak dipakai.</summary>
    public string VirtualCameraText => _vcamStatus.State switch
    {
        VirtualCameraState.Starting => Loc.Get("Vcam_Starting"),
        VirtualCameraState.Active => Loc.Get("Vcam_Active"),
        VirtualCameraState.Failed => _vcamStatus.Issue switch
        {
            VirtualCameraIssue.DriverFilesMissing => Loc.Get("Vcam_ErrFiles"),
            VirtualCameraIssue.DriverInstallFailed => Loc.Get("Vcam_ErrInstall"),
            _ => Loc.Get("Vcam_ErrMemory")
        },
        _ => string.Empty
    };

    /// <summary>Label resolusi dari ukuran gambar yang benar-benar diterima (bisa lebih rendah dari pilihan bila ponsel menolak), fps dari sesi aktif.</summary>
    private string BuildStreamInfo(IDCam.Streaming.H264.VideoDimensions source)
    {
        var known = Enum.GetValues<StreamResolution>().Where(res => res.ToSize().Height == source.Height).Cast<StreamResolution?>().FirstOrDefault();
        var size = known is { } match ? $"{match.ToSize().Height}p" : $"{source.Width}x{source.Height}";
        return $"Live Camera ({size}, {_activeFrameRate} FPS)";
    }

    /// <summary>Resolusi dan fps dibaca saat sesi dimulai. Kamera depan/belakang berganti seketika; rotasi dan cermin berlaku langsung.</summary>
    private void NoteRestartNeeded()
    {
        if (!_loading && IsStreaming) Notice = Loc.Base("Cam_NoticeRestart");
    }

    // Teks dari library disimpan apa adanya (Indonesia) dan diterjemahkan saat dibaca, sehingga ikut berganti bahasa tanpa memuat ulang status.
    public string DeviceTitle { get => Loc.Translate(_deviceTitle); private set => SetProperty(ref _deviceTitle, value); }
    public string DeviceSubtitle { get => Loc.Translate(_deviceSubtitle); private set => SetProperty(ref _deviceSubtitle, value); }
    public string StatusText { get => Loc.Translate(_statusText); private set => SetProperty(ref _statusText, value); }
    public string StatusHint { get => Loc.Translate(_statusHint); private set => SetProperty(ref _statusHint, value); }
    public DeviceStatusKind StatusKind { get => _statusKind; private set => SetProperty(ref _statusKind, value); }
    public string Notice { get => Loc.Translate(_notice); private set => SetProperty(ref _notice, value); }

    private void OnLanguageChanged()
    {
        foreach (var name in new[]
                 {
                     nameof(DeviceTitle), nameof(DeviceSubtitle), nameof(StatusText), nameof(StatusHint), nameof(Notice),
                     nameof(ToggleText), nameof(PreviewStatusText), nameof(PreviewStatusHint), nameof(VirtualCameraText)
                 })
            OnPropertyChanged(name);
        Controls.OnLanguageChanged();
        Filters.OnLanguageChanged();
        Device.OnLanguageChanged();
    }

    // ---- Perangkat ----

    private void Apply(DeviceSnapshot snapshot)
    {
        _activeSerial = snapshot.ActiveSerial;

        var target = snapshot.StreamTarget?.Device.Serial;
        if (target != _targetSerial)
        {
            _targetSerial = target;
            OnPropertyChanged(nameof(IsToggleEnabled));
        }

        var view = DeviceStatusPresenter.Present(snapshot);
        Device.Apply(snapshot, view);           // tombol Connect/Disconnect mengikuti snapshot adb, bukan keinginan pengguna
        if (view == _lastView) return;          // tidak ada yang berubah secara tampilan: jangan sentuh satu properti pun
        _lastView = view;

        Notice = string.Empty;
        DeviceTitle = view.Title;
        DeviceSubtitle = view.Subtitle;
        StatusText = view.StatusText;
        StatusHint = view.StatusHint;
        StatusKind = view.Kind;
        OnPropertyChanged(nameof(PreviewStatusText));
        OnPropertyChanged(nameof(PreviewStatusHint));
    }

    /// <summary>
    /// Dipanggil tombol Disconnect SEBELUM transport diputus: membatalkan start/ganti kamera yang menggantung lalu menghentikan sesi. StopAsync mematikan senter,
    /// mengembalikan zoom/kontrol, dan membuang decoder, pump, dan server di ponsel. Gagal berhenti = exception: transport tidak diputus di bawah sesi yang masih hidup.
    /// </summary>
    private async Task StopForDisconnectAsync()
    {
        _startCts?.Cancel();
        _switchCts?.Cancel();
        await _streamer.StopAsync().ConfigureAwait(true);
    }

    // ---- Pengaturan kamera ----

    private void LoadFrom(AppSettings s)
    {
        var previousResolution = _resolution;
        var previousFrameRate = _frameRate;
        var previousVirtualCameraEnabled = _vcamEnabled;
        var previousAspect = _previewAspect;
        var previousFallback = _allowAspectCropFallback;
        _loading = true;
        try
        {
            Camera = s.DefaultCamera;
            Resolution = s.DefaultResolution;
            FrameRate = s.DefaultFrameRate;
            Rotation = s.Rotation;
            Mirror = s.MirrorImage;
            _vcamEnabled = s.VirtualCameraEnabled;
            _showStreamInfo = s.ShowStreamInfo;
            _showGrid = s.ShowCompositionGrid;
            _showConnectionIndicator = s.ShowConnectionIndicator;
            _overlayColor = s.OverlayColor;
            _previewAspect = s.PreviewAspect;
            _allowAspectCropFallback = s.AllowAspectCropFallback;
            OnPropertyChanged(nameof(PreviewAspectRatio));
            // Hanya bila bagian Filters pada pengaturan benar-benar berubah (mis. "Pulihkan default"). Perubahan pengaturan lain, misalnya pilihan kamera yang
            // baru disimpan, tidak boleh menimpa nilai slider yang sedang digeser dan belum sempat tersimpan.
            if (s.Filters != _knownFilters)
            {
                _knownFilters = s.Filters;
                Filters.Load(s.Filters);
            }
        }
        finally { _loading = false; }
        OnPropertyChanged(nameof(IsStreamInfoVisible));
        OnPropertyChanged(nameof(IsGridVisible));
        OnPropertyChanged(nameof(IsConnectionIndicatorVisible));
        OnPropertyChanged(nameof(OverlayBrush));
        OnPropertyChanged(nameof(OverlayGridBrush));
        var streamQualityChanged = _resolution != previousResolution || _frameRate != previousFrameRate || previousAspect != _previewAspect
            || previousFallback != _allowAspectCropFallback;
        if (IsStreaming && streamQualityChanged && _targetSerial is { } serial)
            _ = RestartStreamForQualityAsync(serial);

        if (IsStreaming && !streamQualityChanged && previousVirtualCameraEnabled != _vcamEnabled)
            UpdateVirtualCamera(_streamStatus);
    }

    /// <summary>Menyimpan filter (dipanggil setelah jeda singkat dari slider, atau seketika saat Reset). Hanya filter yang disentuh; senter dan zoom tidak pernah disimpan.</summary>
    private Task PersistFiltersAsync(FilterSettings filters)
    {
        Volatile.Write(ref _latestFilters, filters);
        return SaveFiltersAsync();   // Task dilacak oleh FilterViewModel; SaveFiltersAsync tidak melempar
    }

    /// <summary>
    /// Penulisan atomik terhadap pengaturan TERBARU: hanya <c>Filters</c> yang diganti, dan nilainya dibaca di dalam kunci penyimpanan. Tidak ada salinan
    /// pengaturan lama yang bisa menimpa pilihan kamera/rotasi yang disimpan bersamaan, dan dua penulisan filter yang berurutan selalu berakhir pada nilai terbaru.
    /// </summary>
    private async Task SaveFiltersAsync()
    {
        Interlocked.Increment(ref _pendingSaves);
        try
        {
            var saved = await _settings.UpdateAsync(s => s with { Filters = Volatile.Read(ref _latestFilters) }).ConfigureAwait(false);
            _knownFilters = saved.Filters;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Gagal menyimpan pengaturan filter.");
        }
        finally
        {
            Interlocked.Decrement(ref _pendingSaves);
        }
    }

    /// <summary>Menghentikan worker FramePipeline dan timer simpan filter. Dipanggil ServiceProvider saat aplikasi ditutup, setelah streaming dihentikan.</summary>
    public void Dispose()
    {
        _streamer.FrameReady -= _pipeline.Submit;
        _pipeline.Dispose();
        _frameFanOut.Dispose();
        Filters.Dispose();
    }

    /// <summary>
    /// Dipanggil saat aplikasi ditutup: menyimpan perubahan slider yang masih menunggu jeda debounce agar nilai terakhir tidak hilang.
    /// Memakai <c>ConfigureAwait(false)</c> di seluruh jalur sehingga aman ditunggu secara sinkron dari <c>OnExit</c>.
    /// </summary>
    public async Task FlushPendingAsync()
    {
        // Menyerahkan perubahan yang masih menunggu jeda lalu menunggu semua penyimpanan filter yang sudah dimulai; setelah itu pilihan kamera.
        await Filters.FlushAsync().ConfigureAwait(false);
        Task[] running;
        lock (_cameraSaves) running = _cameraSaves.Where(t => !t.IsCompleted).ToArray();
        if (running.Length > 0) { try { await Task.WhenAll(running).ConfigureAwait(false); } catch { /* sudah dicatat */ } }
    }

    private void Persist()
    {
        if (_loading) return;
        var task = PersistAsync();
        lock (_cameraSaves) _cameraSaves.Add(task);
        task.ContinueWith(t => { lock (_cameraSaves) _cameraSaves.Remove(t); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task PersistAsync()
    {
        Interlocked.Increment(ref _pendingSaves);
        try
        {
            // Nilai kamera dibaca di dalam kunci penyimpanan (nilai terbaru yang menang), dan Filters tidak disentuh.
            var saved = await _settings.UpdateAsync(s => s with
            {
                DefaultCamera = _camera,
                DefaultResolution = _resolution,
                DefaultFrameRate = _frameRate,
                Rotation = _rotation,
                MirrorImage = _mirror
            }).ConfigureAwait(false);
            _knownFilters = saved.Filters;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Gagal menyimpan pilihan kamera.");
        }
        finally
        {
            Interlocked.Decrement(ref _pendingSaves);
        }
    }
}
