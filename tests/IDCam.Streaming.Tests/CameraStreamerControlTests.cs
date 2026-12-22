using IDCam.Core.Settings;
using IDCam.Streaming.Control;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using System.IO;

namespace IDCam.Streaming.Tests;

internal sealed class FakeProbe : ICameraProbe
{
    public CameraCapabilities Result { get; set; } = new("0", TorchSupport.Supported, 10.0);
    public bool Throws { get; set; }
    public List<CameraFacing> Requested { get; } = new();

    public Task<CameraCapabilities> ProbeAsync(string serial, CameraFacing facing, CancellationToken cancellationToken)
    {
        lock (Requested) Requested.Add(facing);
        if (Throws) throw new StreamingException(StreamFailure.ControlFailed, "gagal");
        // Kamera depan di ponsel palsu: tanpa senter.
        return Task.FromResult(facing == CameraFacing.Front ? Result with { Torch = TorchSupport.Unsupported } : Result);
    }
}

/// <summary>Senter dan zoom pada sesi sungguhan (soket kontrol lewat TCP lokal, server dan decoder palsu).</summary>
public class CameraStreamerControlTests
{
    private static readonly byte[] Video = Convert.FromHexString(
        "000000016742c01fda014016ec0440000003004000000f23c60ca8" + "0000000168ce3c80" + "0000000165" + new string('a', 400));

    private static CameraStreamRequest Request(CameraFacing camera = CameraFacing.Back) => new("SERIAL123", camera, StreamResolution.P1080, 30);

    private static CameraStreamer Create(FakeStreamAdb adb, FakeProbe? probe) => new(adb, new FakeServerFile(), new FakeDecoderFactory(), NullLogger<CameraStreamer>.Instance, probe);

    private static async Task<T> Eventually<T>(Func<T> read, Func<T, bool> ok, int timeoutMs = 3000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        var value = read();
        while (!ok(value) && Environment.TickCount64 < until) { await Task.Delay(10); value = read(); }
        return value;
    }

    [Fact]
    public async Task Sesi_memakai_satu_server_dengan_soket_video_dan_kontrol_dan_kontrol_siap_setelah_pemeriksaan()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe());
        Assert.Equal(CameraControlState.None, streamer.Control);

        await streamer.StartAsync(Request());
        var state = await Eventually(() => streamer.Control, s => s.Ready);

        Assert.True(state.Ready);
        Assert.Equal(TorchSupport.Supported, state.Torch);
        Assert.False(state.TorchOn);
        Assert.Equal(1.0, state.NativeZoom);
        Assert.True(state.NativeZoomAvailable);
        Assert.Single(adb.Servers);
        Assert.Equal(1, device.ControlConnections);
        Assert.Equal(1, adb.PushCount);
    }

    [Fact]
    public async Task Senter_lewat_sesi_sungguhan_menyala_setelah_konfirmasi_dan_mati_otomatis_saat_berhenti()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe());
        await streamer.StartAsync(Request());
        await Eventually(() => streamer.Control, s => s.Ready);

        var turnOn = streamer.SetTorchAsync(true);
        await Eventually(() => device.ControlBytes, b => b.Length >= 2);
        Assert.False(streamer.Control.TorchOn);                       // belum dikonfirmasi: belum ON
        adb.Server!.EmitLine("[server] INFO: Turn camera torch on");
        await turnOn;
        Assert.True(streamer.Control.TorchOn);
        Assert.Equal(new byte[] { 18, 1 }, device.ControlBytes);

        await streamer.StopAsync();

        Assert.False(streamer.Control.TorchOn);
        Assert.Equal(CameraControlState.None, streamer.Control);
        var bytes = await Eventually(() => device.ControlBytes, b => b.Length >= 4);
        Assert.Equal(new byte[] { 18, 1, 18, 0 }, bytes);              // perintah mati dikirim sebelum sesi ditutup
    }

    [Fact]
    public async Task Senter_dan_zoom_ditolak_saat_kamera_belum_menyala()
    {
        await using var device = new FakeDevice();
        await using var streamer = Create(new FakeStreamAdb(device), new FakeProbe());
        var torch = await Assert.ThrowsAsync<StreamingException>(() => streamer.SetTorchAsync(true));
        Assert.Equal(StreamFailure.ControlUnavailable, torch.Kind);
        var zoom = await Assert.ThrowsAsync<StreamingException>(() => streamer.SetNativeZoomAsync(2.0));
        Assert.Equal(StreamFailure.ControlUnavailable, zoom.Kind);
    }

    [Fact]
    public async Task Zoom_tidak_membuat_sesi_baru_dan_tidak_mengubah_resolusi_atau_fps()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe());
        await streamer.StartAsync(Request());
        await Eventually(() => streamer.Control, s => s.Ready);
        var statesBefore = streamer.Status;

        for (var i = 1; i <= 5; i++)
        {
            var task = streamer.SetNativeZoomAsync(1.0 + i * 0.3);
            // Ponsel palsu mengonfirmasi setiap langkah.
            var target = IDCam.Core.Imaging.ZoomMath.NativeIndex(1.0 + i * 0.3, IDCam.Core.Imaging.ZoomMath.MaxNativeIndex(10.0));
            var currentIndex = IDCam.Core.Imaging.ZoomMath.NativeIndex(streamer.Control.NativeZoom, 99);
            var steps = Math.Abs(target - currentIndex);
            var emitted = 0;
            while (!task.IsCompleted)
            {
                var received = device.ControlBytes.Count(b => b is 19 or 20);
                while (emitted < received && emitted < 1000) { emitted++; adb.Server!.EmitLine($"[server] INFO: Set camera zoom: {(float)Math.Pow(IDCam.Core.Imaging.ZoomMath.NativeStep, Math.Min(target, currentIndex + (target >= currentIndex ? emitted : -emitted)))}".Replace(',', '.')); }
                await Task.Delay(5);
            }
            await task;
            Assert.True(steps >= 0);
        }

        Assert.Single(adb.Servers);          // tidak ada server/sesi kedua
        Assert.Equal(1, adb.PushCount);
        Assert.Equal(statesBefore, streamer.Status);  // status streaming dan ukuran keluaran tidak berubah
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Contains("camera_ar=16:9", adb.LastServerArguments!);
        Assert.Contains("max_size=1920", adb.LastServerArguments!);
        Assert.Contains("camera_fps=30", adb.LastServerArguments!);
    }

    [Fact]
    public async Task Ganti_kamera_mematikan_senter_dan_mengembalikan_zoom_ke_awal()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        var probe = new FakeProbe();
        await using var streamer = Create(adb, probe);
        await streamer.StartAsync(Request());
        await Eventually(() => streamer.Control, s => s.Ready);

        var on = streamer.SetTorchAsync(true);
        await Eventually(() => device.ControlBytes, b => b.Length >= 2);
        adb.Server!.EmitLine("[server] INFO: Turn camera torch on");
        await on;
        Assert.True(streamer.Control.TorchOn);

        await streamer.SwitchCameraAsync(CameraFacing.Front);
        var state = await Eventually(() => streamer.Control, s => s.Ready);

        Assert.False(state.TorchOn);                         // senter tidak ikut ke kamera baru
        Assert.Equal(1.0, state.NativeZoom);
        Assert.Equal(TorchSupport.Unsupported, state.Torch); // kamera depan ponsel palsu tidak punya senter
        Assert.Equal(new[] { CameraFacing.Back, CameraFacing.Front }, probe.Requested.Take(2).ToArray());
        Assert.DoesNotContain(adb.ServerArguments[1], a => a.StartsWith("camera_torch="));
        var ex = await Assert.ThrowsAsync<StreamingException>(() => streamer.SetTorchAsync(true));
        Assert.Equal(StreamFailure.Unsupported, ex.Kind);
    }

    [Fact]
    public async Task Koneksi_putus_di_tengah_sesi_mematikan_status_senter_dan_zoom()
    {
        await using var device = new FakeDevice { Payload = Video, KeepOpenAfterPayload = true };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe());
        var changes = new List<CameraControlState>();
        streamer.ControlChanged += (_, s) => { lock (changes) changes.Add(s); };
        await streamer.StartAsync(Request());
        await Eventually(() => streamer.Control, s => s.Ready);

        var on = streamer.SetTorchAsync(true);
        await Eventually(() => device.ControlBytes, b => b.Length >= 2);
        adb.Server!.EmitLine("[server] INFO: Turn camera torch on");
        await on;

        adb.Server.ExitNow(1);                                  // server di ponsel mati / kabel dicabut
        await Eventually(() => streamer.Status.State, s => s == StreamState.Failed);
        var state = await Eventually(() => streamer.Control, s => !s.Ready);

        Assert.Equal(StreamState.Failed, streamer.Status.State);
        Assert.False(state.TorchOn);
        Assert.Equal(CameraControlState.None, state);
    }

    [Fact]
    public async Task Pemeriksaan_gagal_menonaktifkan_senter_dan_zoom_native_tetapi_streaming_tetap_jalan()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe { Throws = true });
        await streamer.StartAsync(Request());
        var state = await Eventually(() => streamer.Control, s => s.Ready);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(TorchSupport.Unsupported, state.Torch);
        Assert.False(state.NativeZoomAvailable);   // pemanggil memakai zoom digital
    }

    [Fact]
    public async Task Tanpa_probe_terdaftar_kontrol_tetap_aman_tanpa_senter_dan_zoom_native()
    {
        await using var device = new FakeDevice { Payload = Video };
        await using var streamer = Create(new FakeStreamAdb(device), null);
        await streamer.StartAsync(Request());
        var state = await Eventually(() => streamer.Control, s => s.Ready);
        Assert.Equal(TorchSupport.Unsupported, state.Torch);
        Assert.False(state.NativeZoomAvailable);
    }

    [Fact]
    public async Task Restart_Start_mengembalikan_senter_mati_dan_zoom_awal()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeProbe());
        await streamer.StartAsync(Request());
        await Eventually(() => streamer.Control, s => s.Ready);
        var on = streamer.SetTorchAsync(true);
        await Eventually(() => device.ControlBytes, b => b.Length >= 2);
        adb.Server!.EmitLine("[server] INFO: Turn camera torch on");
        await on;

        await streamer.StartAsync(Request());
        var state = await Eventually(() => streamer.Control, s => s.Ready);
        Assert.False(state.TorchOn);
        Assert.Equal(1.0, state.NativeZoom);
    }
}
