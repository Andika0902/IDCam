using System.Globalization;
using System.Windows.Input;
using IDCam.App.Localization;
using IDCam.App.Mvvm;
using IDCam.Core.Imaging;
using IDCam.Streaming;
using IDCam.Streaming.Control;
using IDCam.Streaming.Processing;
using Microsoft.Extensions.Logging;

namespace IDCam.App.ViewModels;

/// <summary>
/// Senter dan zoom pada panel Kamera. Semua yang tampil adalah keadaan yang dikonfirmasi ponsel (<see cref="ICameraStreamer.Control"/>), bukan yang diminta:
/// saklar senter hanya berubah setelah perintah berhasil, dan angka zoom adalah rasio aktual. Zoom memakai zoom bawaan kamera bila ada
/// (<see cref="CameraControlState.NativeZoomAvailable"/>), selain itu zoom digital (crop + skala di PC). Keduanya diberi label berbeda.
/// Kelas ini tidak bergantung pada WPF.
/// </summary>
public sealed class CameraControlsViewModel : ObservableObject
{
    private readonly ICameraStreamer _streamer;
    private readonly FramePipeline _pipeline;
    private readonly ILogger _logger;
    private readonly UiDispatcher _ui = new();

    private CameraControlState _state = CameraControlState.None;
    private bool _streaming;
    private double _zoomValue = ZoomMath.Min;
    private bool _torchBusy;
    private string _torchMessage = string.Empty;   // teks dasar (Indonesia) atau pesan library; diterjemahkan saat dibaca
    private string _zoomMessage = string.Empty;

    public CameraControlsViewModel(ICameraStreamer streamer, FramePipeline pipeline, ILogger logger)
    {
        _streamer = streamer;
        _pipeline = pipeline;
        _logger = logger;
        ResetZoomCommand = new RelayCommand(ResetZoom, () => IsZoomEnabled);
        // ControlChanged dipicu di thread latar; keadaan hanya disentuh di UI thread.
        _streamer.ControlChanged += (_, state) => _ui.Post(() => ApplyState(state));
        ApplyState(_streamer.Control);
    }

    public ICommand ResetZoomCommand { get; }

    /// <summary>Dipanggil CameraViewModel saat kamera menyala/mati dari sisi UI.</summary>
    public void SetStreaming(bool streaming)
    {
        if (_streaming == streaming) return;
        _streaming = streaming;
        if (!streaming) ApplyState(CameraControlState.None);
        else NotifyAll();
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(TorchStatusText));
        OnPropertyChanged(nameof(ZoomKindText));
        OnPropertyChanged(nameof(ZoomStatusText));
    }

    // ------------------------------------------------------------------ Senter

    public bool IsTorchAvailable => _streaming && _state.Ready && _state.Torch == TorchSupport.Supported && !_torchBusy;

    /// <summary>Keadaan senter yang terkonfirmasi. Mengubahnya dari UI hanya MEMINTA perubahan; nilai baru muncul setelah ponsel mengonfirmasi.</summary>
    public bool TorchOn
    {
        get => _state.TorchOn;
        set => _ = ApplyTorchAsync(value);
    }

    public string TorchStatusText
    {
        get
        {
            if (!_streaming) return Loc.Get("Cam_TorchNeedCamera");
            if (!_state.Ready) return Loc.Get("Cam_Checking");
            if (_state.Torch != TorchSupport.Supported) return Loc.Get("Cam_TorchUnsupported");
            if (_torchBusy) return Loc.Get("Cam_TorchBusy");
            return Loc.Translate(_torchMessage);
        }
    }

    private async Task ApplyTorchAsync(bool want)
    {
        // Ditunda satu giliran: binding dua arah baru selesai memperbarui sumber setelah setter kembali, dan baru setelah itu pemberitahuan
        // "nilai sebenarnya" ke UI berlaku. Tanpa ini saklar akan tetap di posisi yang digeser pengguna walau perintah gagal.
        await Task.Yield();

        if (!IsTorchAvailable || want == _state.TorchOn)
        {
            OnPropertyChanged(nameof(TorchOn));
            return;
        }

        _torchBusy = true;
        _torchMessage = string.Empty;
        NotifyTorch();
        try
        {
            await _streamer.SetTorchAsync(want).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { /* sesi berakhir */ }
        catch (StreamingException ex) { _torchMessage = ex.Message; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Senter gagal diubah karena galat tak terduga.");
            _torchMessage = Loc.Base("Cam_ErrTorch");
        }
        finally
        {
            _torchBusy = false;
            NotifyTorch();
        }
    }

    private void NotifyTorch()
    {
        OnPropertyChanged(nameof(TorchOn));
        OnPropertyChanged(nameof(IsTorchAvailable));
        OnPropertyChanged(nameof(TorchStatusText));
    }

    // ------------------------------------------------------------------ Zoom

    public bool IsZoomEnabled => _streaming && _state.Ready;
    public bool IsNativeZoom => _state.NativeZoomAvailable;
    public double ZoomMinimum => ZoomMath.Min;
    public double ZoomMaximum => _state.NativeZoomAvailable ? _state.NativeZoomMax : ZoomMath.DigitalMax;

    /// <summary>Posisi slider (nilai yang diminta). Nilai aktual ada di <see cref="ZoomText"/>.</summary>
    public double ZoomValue
    {
        get => _zoomValue;
        set
        {
            var clamped = double.IsNaN(value) ? ZoomMath.Min : Math.Clamp(value, ZoomMath.Min, ZoomMaximum);
            if (!SetProperty(ref _zoomValue, clamped)) return;
            if (!IsZoomEnabled) return;
            if (_state.NativeZoomAvailable) _ = ApplyNativeZoomAsync(clamped);
            else
            {
                _pipeline.DigitalZoom = clamped;   // crop + skala di PC: seketika, tanpa menyentuh ponsel
                OnPropertyChanged(nameof(ZoomText));
            }
        }
    }

    /// <summary>Rasio zoom aktual: dari ponsel untuk zoom bawaan, dari pipeline untuk zoom digital. Selalu satu angka desimal, mis. 1.0x, 1.5x.</summary>
    public string ZoomText => FormatZoom(_state.NativeZoomAvailable ? _state.NativeZoom : _pipeline.DigitalZoom);

    /// <summary>Jenis zoom yang sedang dipakai, atau alasan zoom belum bisa dipakai.</summary>
    public string ZoomKindText
    {
        get
        {
            if (!_streaming) return Loc.Get("Cam_ZoomNeedCamera");
            if (!_state.Ready) return Loc.Get("Cam_Checking");
            return Loc.Get(_state.NativeZoomAvailable ? "Cam_ZoomNative" : "Cam_ZoomDigital");
        }
    }

    public string ZoomStatusText => Loc.Translate(_zoomMessage);

    /// <summary>Selalu mengirim 1,0x walau slider sudah di 1,0 (mis. setelah zoom gagal, ponsel mungkin tidak berada di 1,0x).</summary>
    private void ResetZoom()
    {
        if (!IsZoomEnabled) return;
        _zoomValue = ZoomMath.Min;
        OnPropertyChanged(nameof(ZoomValue));
        if (_state.NativeZoomAvailable) _ = ApplyNativeZoomAsync(ZoomMath.Min);
        else _pipeline.DigitalZoom = ZoomMath.Min;
        OnPropertyChanged(nameof(ZoomText));
    }

    private async Task ApplyNativeZoomAsync(double ratio)
    {
        _zoomMessage = string.Empty;
        try
        {
            await _streamer.SetNativeZoomAsync(ratio).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { /* sesi berakhir */ }
        catch (StreamingException ex) { _zoomMessage = ex.Message; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Zoom gagal diubah karena galat tak terduga.");
            _zoomMessage = Loc.Base("Cam_ErrZoom");
        }
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(ZoomStatusText));
    }

    private static string FormatZoom(double ratio) => ratio.ToString("0.0", CultureInfo.InvariantCulture) + "x";

    // ------------------------------------------------------------------ Keadaan sesi

    private void ApplyState(CameraControlState state)
    {
        var wasReady = _state.Ready;
        _state = state;

        if (!state.Ready)
        {
            // Belum ada sesi, kamera sedang diganti, atau kemampuan baru diperiksa: zoom kembali ke 1,0x, gambar kembali ke kondisi awal.
            _pipeline.DigitalZoom = ZoomMath.Min;
            _zoomValue = ZoomMath.Min;
            _torchBusy = false;
            if (wasReady) { _torchMessage = string.Empty; _zoomMessage = string.Empty; }
        }
        else if (!state.NativeZoomAvailable)
        {
            _zoomValue = Math.Clamp(_zoomValue, ZoomMath.Min, ZoomMath.DigitalMax);
        }
        NotifyAll();
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(TorchOn));
        OnPropertyChanged(nameof(IsTorchAvailable));
        OnPropertyChanged(nameof(TorchStatusText));
        OnPropertyChanged(nameof(IsZoomEnabled));
        OnPropertyChanged(nameof(IsNativeZoom));
        OnPropertyChanged(nameof(ZoomMaximum));
        OnPropertyChanged(nameof(ZoomValue));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(ZoomKindText));
        OnPropertyChanged(nameof(ZoomStatusText));
        (ResetZoomCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}
