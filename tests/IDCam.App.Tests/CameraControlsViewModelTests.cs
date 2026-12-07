using IDCam.App.Localization;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using IDCam.Streaming;
using IDCam.Streaming.Control;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Processing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.App.Tests;

internal sealed class FakeStreamer : ICameraStreamer
{
    private CameraControlState _control = CameraControlState.None;
    public StreamStatus Status => StreamStatus.Idle;
    public CameraControlState Control => _control;
    public event EventHandler<StreamStatus>? StatusChanged { add { } remove { } }
    public event FrameHandler? FrameReady { add { } remove { } }
    public event EventHandler<CameraControlState>? ControlChanged;
    public event EventHandler? SessionClosed { add { } remove { } }

    public int StartCalls, SwitchCalls, StopCalls;
    public List<bool> TorchRequests { get; } = new();
    public List<double> ZoomRequests { get; } = new();
    public TaskCompletionSource? TorchGate { get; set; }
    public Exception? TorchThrows { get; set; }
    public Exception? ZoomThrows { get; set; }

    public void Publish(CameraControlState state) { _control = state; ControlChanged?.Invoke(this, state); }

    public Task StartAsync(CameraStreamRequest request, CancellationToken cancellationToken = default) { StartCalls++; return Task.CompletedTask; }
    public Task SwitchCameraAsync(CameraFacing camera, CancellationToken cancellationToken = default) { SwitchCalls++; return Task.CompletedTask; }
    public Task StopAsync() { StopCalls++; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public async Task SetTorchAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        TorchRequests.Add(enabled);
        if (TorchGate is not null) await TorchGate.Task;
        if (TorchThrows is not null) throw TorchThrows;
        Publish(_control with { TorchOn = enabled });   // ponsel mengonfirmasi
    }

    public Task<double> SetNativeZoomAsync(double ratio, CancellationToken cancellationToken = default)
    {
        ZoomRequests.Add(ratio);
        if (ZoomThrows is not null) throw ZoomThrows;
        Publish(_control with { NativeZoom = ratio });
        return Task.FromResult(ratio);
    }
}

[Collection("Loc")]
public sealed class CameraControlsViewModelTests : IDisposable
{
    private readonly FakeStreamer _streamer = new();
    private readonly List<byte[]> _frames = new();
    private readonly FramePipeline _pipeline;

    public CameraControlsViewModelTests()
    {
        Loc.SetLanguage(AppLanguage.Indonesian);
        _pipeline = new FramePipeline((_, _, _) => { });
    }

    public void Dispose() { _pipeline.Dispose(); Loc.SetLanguage(AppLanguage.Indonesian); }

    private CameraControlsViewModel Create(bool streaming = true, CameraControlState? state = null)
    {
        var vm = new CameraControlsViewModel(_streamer, _pipeline, NullLogger.Instance);
        if (streaming) vm.SetStreaming(true);
        if (state is not null) _streamer.Publish(state);
        return vm;
    }

    private static CameraControlState Ready(TorchSupport torch = TorchSupport.Supported, double nativeMax = 1.0)
        => new(true, torch, false, nativeMax, 1.0);

    private static async Task<bool> WaitFor(Func<bool> cond, int ms = 3000)
    {
        var until = Environment.TickCount64 + ms;
        while (!cond() && Environment.TickCount64 < until) await Task.Delay(5);
        return cond();
    }

    // ---------------------------------------------------------------- Senter

    [Fact]
    public async Task Senter_tidak_tampil_ON_sebelum_perintah_benar_benar_berhasil()
    {
        var vm = Create(state: Ready());
        _streamer.TorchGate = new TaskCompletionSource();
        Assert.True(vm.IsTorchAvailable);
        Assert.False(vm.TorchOn);

        vm.TorchOn = true;
        Assert.True(await WaitFor(() => _streamer.TorchRequests.Count == 1));
        Assert.False(vm.TorchOn);                                   // masih menunggu ponsel
        Assert.False(vm.IsTorchAvailable);                          // tidak bisa ditekan dua kali
        Assert.Equal(Loc.Get("Cam_TorchBusy"), vm.TorchStatusText);

        _streamer.TorchGate.SetResult();
        Assert.True(await WaitFor(() => vm.TorchOn));
        Assert.True(vm.IsTorchAvailable);
    }

    [Fact]
    public async Task Senter_gagal_tetap_OFF_dan_pesan_ditampilkan()
    {
        var vm = Create(state: Ready());
        _streamer.TorchThrows = new StreamingException(StreamFailure.ControlFailed, "Ponsel tidak menanggapi perintah senter.");
        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        vm.TorchOn = true;
        Assert.True(await WaitFor(() => vm.TorchStatusText.Contains("tidak menanggapi")));
        Assert.False(vm.TorchOn);
        Assert.Contains("TorchOn", notified);                        // UI diberi tahu agar saklar kembali ke OFF
        Assert.True(vm.IsTorchAvailable);                            // bisa dicoba lagi
    }

    [Fact]
    public async Task Pesan_kesalahan_senter_mengikuti_bahasa()
    {
        var vm = Create(state: Ready());
        _streamer.TorchThrows = new StreamingException(StreamFailure.ControlFailed, "Ponsel tidak menanggapi perintah senter.");
        vm.TorchOn = true;
        Assert.True(await WaitFor(() => vm.TorchStatusText.Length > 0 && !vm.TorchStatusText.StartsWith("Menunggu")));
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("The phone did not respond to the flashlight command.", vm.TorchStatusText);
    }

    [Fact]
    public async Task Kamera_tanpa_senter_menampilkan_tidak_didukung_dan_tidak_mengirim_perintah()
    {
        var vm = Create(state: Ready(TorchSupport.Unsupported));
        Assert.False(vm.IsTorchAvailable);
        Assert.Equal(Loc.Get("Cam_TorchUnsupported"), vm.TorchStatusText);
        vm.TorchOn = true;
        await Task.Delay(100);
        Assert.Empty(_streamer.TorchRequests);
        Assert.False(vm.TorchOn);
    }

    [Fact]
    public async Task Kamera_belum_menyala_atau_belum_siap_senter_tidak_tersedia()
    {
        var off = Create(streaming: false);
        Assert.False(off.IsTorchAvailable);
        Assert.Equal(Loc.Get("Cam_TorchNeedCamera"), off.TorchStatusText);
        off.TorchOn = true;
        await Task.Delay(80);
        Assert.Empty(_streamer.TorchRequests);

        var checking = Create(streaming: true);   // sesi berjalan, pemeriksaan kemampuan belum selesai
        Assert.False(checking.IsTorchAvailable);
        Assert.Equal(Loc.Get("Cam_Checking"), checking.TorchStatusText);
    }

    [Fact]
    public void Senter_otomatis_OFF_saat_kamera_dimatikan_diganti_atau_koneksi_putus()
    {
        var vm = Create(state: Ready());
        _streamer.Publish(Ready() with { TorchOn = true });
        Assert.True(vm.TorchOn);

        _streamer.Publish(CameraControlState.None);                  // streamer: sesi berakhir/ganti kamera/koneksi putus
        Assert.False(vm.TorchOn);
        Assert.False(vm.IsTorchAvailable);

        _streamer.Publish(Ready() with { TorchOn = true });
        vm.SetStreaming(false);                                      // pengguna mematikan kamera
        Assert.False(vm.TorchOn);
    }

    // ---------------------------------------------------------------- Zoom

    [Fact]
    public void Zoom_default_1_0x_dengan_rentang_1_sampai_batas_digital()
    {
        var vm = Create(state: Ready());
        Assert.Equal("1.0x", vm.ZoomText);
        Assert.Equal(1.0, vm.ZoomValue);
        Assert.Equal(1.0, vm.ZoomMinimum);
        Assert.Equal(4.0, vm.ZoomMaximum);
        Assert.False(vm.IsNativeZoom);
        Assert.True(vm.IsZoomEnabled);
    }

    [Fact]
    public void Tanpa_zoom_bawaan_dipakai_zoom_digital_di_pipeline_dan_diberi_label_digital()
    {
        var vm = Create(state: Ready(nativeMax: 1.0));
        Assert.Equal(Loc.Get("Cam_ZoomDigital"), vm.ZoomKindText);

        vm.ZoomValue = 2.5;
        Assert.Equal(2.5, _pipeline.DigitalZoom);
        Assert.Equal("2.5x", vm.ZoomText);
        Assert.Empty(_streamer.ZoomRequests);                        // tidak menyentuh ponsel
    }

    [Fact]
    public void Zoom_digital_dijepit_ke_1_sampai_4()
    {
        var vm = Create(state: Ready());
        vm.ZoomValue = 99; Assert.Equal(4.0, vm.ZoomValue); Assert.Equal(4.0, _pipeline.DigitalZoom);
        vm.ZoomValue = 0.2; Assert.Equal(1.0, vm.ZoomValue); Assert.Equal(1.0, _pipeline.DigitalZoom);
        vm.ZoomValue = double.NaN; Assert.Equal(1.0, vm.ZoomValue);
    }

    [Fact]
    public void Reset_zoom_digital_mengembalikan_gambar_ke_kondisi_awal()
    {
        var vm = Create(state: Ready());
        vm.ZoomValue = 3.0;
        Assert.Equal(3.0, _pipeline.DigitalZoom);
        vm.ResetZoomCommand.Execute(null);
        Assert.Equal(1.0, vm.ZoomValue);
        Assert.Equal(1.0, _pipeline.DigitalZoom);
        Assert.Equal("1.0x", vm.ZoomText);
        Assert.True(_pipeline.IsIdentity);
    }

    [Fact]
    public async Task Dengan_zoom_bawaan_slider_memakai_kamera_ponsel_bukan_crop_dan_angka_adalah_nilai_terkonfirmasi()
    {
        var vm = Create(state: Ready(nativeMax: 9.4));
        Assert.True(vm.IsNativeZoom);
        Assert.Equal(9.4, vm.ZoomMaximum);
        Assert.Equal(Loc.Get("Cam_ZoomNative"), vm.ZoomKindText);

        vm.ZoomValue = 2.0;
        Assert.True(await WaitFor(() => _streamer.ZoomRequests.Count == 1));
        Assert.Equal(2.0, _streamer.ZoomRequests[0]);
        Assert.Equal(1.0, _pipeline.DigitalZoom);                    // tidak ada crop digital ganda
        Assert.True(await WaitFor(() => vm.ZoomText == "2.0x"));
    }

    [Fact]
    public async Task Zoom_bawaan_gagal_menampilkan_pesan_dan_angka_tetap_nilai_aktual()
    {
        var vm = Create(state: Ready(nativeMax: 9.4));
        _streamer.ZoomThrows = new StreamingException(StreamFailure.ControlFailed, "Ponsel tidak menanggapi perintah zoom.");
        vm.ZoomValue = 3.0;
        Assert.True(await WaitFor(() => vm.ZoomStatusText.Contains("tidak menanggapi")));
        Assert.Equal("1.0x", vm.ZoomText);                           // nilai aktual tidak berubah karena tidak dikonfirmasi
    }

    [Fact]
    public async Task Reset_zoom_bawaan_selalu_mengirim_1_0x()
    {
        var vm = Create(state: Ready(nativeMax: 9.4));
        vm.ZoomValue = 2.0;
        Assert.True(await WaitFor(() => _streamer.ZoomRequests.Count == 1));
        vm.ResetZoomCommand.Execute(null);
        Assert.True(await WaitFor(() => _streamer.ZoomRequests.Count == 2));
        Assert.Equal(1.0, _streamer.ZoomRequests[1]);
        Assert.Equal(1.0, vm.ZoomValue);
        Assert.True(await WaitFor(() => vm.ZoomText == "1.0x"));
    }

    [Fact]
    public void Zoom_kembali_1_0x_saat_kamera_diganti_atau_dimatikan_dan_tidak_pernah_memulai_sesi_baru()
    {
        var vm = Create(state: Ready());
        vm.ZoomValue = 3.0;
        Assert.Equal(3.0, _pipeline.DigitalZoom);

        _streamer.Publish(CameraControlState.None);                  // ganti kamera: sesi lama berakhir
        Assert.Equal(1.0, vm.ZoomValue);
        Assert.Equal(1.0, _pipeline.DigitalZoom);
        Assert.False(vm.IsZoomEnabled);

        _streamer.Publish(Ready());
        vm.ZoomValue = 2.0;
        vm.SetStreaming(false);
        Assert.Equal(1.0, _pipeline.DigitalZoom);

        Assert.Equal(0, _streamer.StartCalls);                       // mengubah zoom tidak pernah memulai ulang streaming
        Assert.Equal(0, _streamer.SwitchCalls);
        Assert.Equal(0, _streamer.StopCalls);
    }

    [Fact]
    public void Zoom_tidak_aktif_sebelum_kamera_menyala()
    {
        var vm = Create(streaming: false);
        Assert.False(vm.IsZoomEnabled);
        Assert.Equal(Loc.Get("Cam_ZoomNeedCamera"), vm.ZoomKindText);
        vm.ZoomValue = 2.0;
        Assert.Equal(1.0, _pipeline.DigitalZoom);
    }

    [Fact]
    public void Label_zoom_mengikuti_bahasa()
    {
        var vm = Create(state: Ready());
        Assert.Equal("Zoom digital (di preview)", vm.ZoomKindText);
        Loc.SetLanguage(AppLanguage.English);
        vm.OnLanguageChanged();
        Assert.Equal("Digital zoom (in preview)", vm.ZoomKindText);
    }
}
