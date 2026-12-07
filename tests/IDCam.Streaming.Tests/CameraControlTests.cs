using IDCam.Core.Imaging;
using IDCam.Streaming.Control;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

/// <summary>Soket kontrol palsu yang berperan sebagai ponsel: membalas perintah dengan baris log yang sama seperti server scrcpy.</summary>
internal sealed class FakePhoneControlStream : Stream
{
    private readonly FakeProcess _server;
    private readonly double _cameraMax;
    private int _zoomIndex;
    private readonly List<byte> _written = new();

    public FakePhoneControlStream(FakeProcess server, double cameraMax = 10.0) { _server = server; _cameraMax = cameraMax; }

    public bool SilentTorch { get; set; }
    public bool TorchFails { get; set; }
    public bool SilentZoom { get; set; }
    public TimeSpan WriteDelay { get; set; }
    public byte[] Written { get { lock (_written) return _written.ToArray(); } }

    private void Handle(ReadOnlySpan<byte> data)
    {
        lock (_written) _written.AddRange(data.ToArray());
        for (var i = 0; i < data.Length; i++)
        {
            switch (data[i])
            {
                case 18:
                    i++;
                    if (SilentTorch) break;
                    _server.EmitLine("[server] INFO: Turn camera torch " + (data[i] == 1 ? "on" : "off"));
                    if (TorchFails) _server.EmitLine("[server] ERROR: Camera error");
                    break;
                case 19 or 20:
                    var max = ZoomMath.MaxNativeIndex(_cameraMax);
                    _zoomIndex = Math.Clamp(_zoomIndex + (data[i] == 19 ? 1 : -1), 0, max);
                    if (!SilentZoom)
                        _server.EmitLine("[server] INFO: Set camera zoom: " + ((float)ZoomMath.NativeRatio(_zoomIndex)).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    break;
            }
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (WriteDelay > TimeSpan.Zero) await Task.Delay(WriteDelay, cancellationToken);
        Handle(buffer.Span);
    }
    public override void Write(byte[] buffer, int offset, int count) => Handle(buffer.AsSpan(offset, count));
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

public class CameraControlTests
{
    private sealed class Rig
    {
        public FakeProcess Server { get; } = new();
        public FakePhoneControlStream Phone { get; }
        public CameraControl Control { get; }
        public List<CameraControlState> Published { get; } = new();

        public Rig(double cameraMax = 10.0, TorchSupport torch = TorchSupport.Supported, bool ready = true)
        {
            Phone = new FakePhoneControlStream(Server, cameraMax);
            Control = new CameraControl(Phone, Server, NullLogger.Instance, (_, s) => { lock (Published) Published.Add(s); },
                ackTimeout: TimeSpan.FromMilliseconds(400), errorGrace: TimeSpan.FromMilliseconds(30));
            if (ready) Control.ApplyCapabilities(new CameraCapabilities("0", torch, cameraMax));
        }
    }

    // ---------------------------------------------------------------- Senter

    [Fact]
    public async Task Senter_didukung_menyala_hanya_setelah_ponsel_mengonfirmasi()
    {
        var rig = new Rig();
        Assert.False(rig.Control.State.TorchOn);
        rig.Phone.SilentTorch = true;   // ponsel menerima byte tetapi tidak mengonfirmasi
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetTorchAsync(true, default));
        Assert.Equal(StreamFailure.ControlFailed, ex.Kind);
        Assert.False(rig.Control.State.TorchOn);                 // tidak pernah tampil ON tanpa konfirmasi
        Assert.DoesNotContain(rig.Published, s => s.TorchOn);

        rig.Phone.SilentTorch = false;
        await rig.Control.SetTorchAsync(true, default);
        Assert.True(rig.Control.State.TorchOn);
        Assert.Equal(new byte[] { 18, 1, 18, 1 }, rig.Phone.Written);

        await rig.Control.SetTorchAsync(false, default);
        Assert.False(rig.Control.State.TorchOn);
    }

    [Fact]
    public async Task Kamera_tanpa_senter_ditolak_tanpa_mengirim_apa_pun()
    {
        var rig = new Rig(torch: TorchSupport.Unsupported);
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetTorchAsync(true, default));
        Assert.Equal(StreamFailure.Unsupported, ex.Kind);
        Assert.Empty(rig.Phone.Written);
        Assert.False(rig.Control.State.TorchOn);
    }

    [Fact]
    public async Task Kamera_belum_siap_ditolak()
    {
        var rig = new Rig(ready: false);
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetTorchAsync(true, default));
        Assert.Equal(StreamFailure.ControlUnavailable, ex.Kind);
        Assert.Empty(rig.Phone.Written);
        var zoom = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetNativeZoomAsync(2.0, default));
        Assert.Equal(StreamFailure.ControlUnavailable, zoom.Kind);
    }

    [Fact]
    public async Task Kesalahan_kamera_setelah_perintah_senter_dilaporkan_dan_senter_tetap_mati()
    {
        var rig = new Rig();
        rig.Phone.TorchFails = true;
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetTorchAsync(true, default));
        Assert.Equal(StreamFailure.ControlFailed, ex.Kind);
        Assert.False(rig.Control.State.TorchOn);
    }

    [Fact]
    public async Task Soket_kontrol_putus_saat_mengirim_menjadi_kesalahan_yang_jelas()
    {
        var stream = new ThrowingStream();
        var server = new FakeProcess();
        var control = new CameraControl(stream, server, NullLogger.Instance, (_, _) => { });
        control.ApplyCapabilities(new CameraCapabilities("0", TorchSupport.Supported, 5.0));
        var ex = await Assert.ThrowsAsync<StreamingException>(() => control.SetTorchAsync(true, default));
        Assert.Equal(StreamFailure.ControlFailed, ex.Kind);
        Assert.False(control.State.TorchOn);
    }

    [Fact]
    public async Task Mematikan_senter_sebelum_sesi_ditutup_dan_tidak_melempar()
    {
        var rig = new Rig();
        await rig.Control.SetTorchAsync(true, default);
        await rig.Control.TryTorchOffAsync();
        Assert.False(rig.Control.State.TorchOn);
        Assert.Equal(new byte[] { 18, 1, 18, 0 }, rig.Phone.Written);

        var broken = new CameraControl(new ThrowingStream(), new FakeProcess(), NullLogger.Instance, (_, _) => { });
        await broken.TryTorchOffAsync();   // tidak melempar
    }

    private sealed class ThrowingStream : Stream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("putus");
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("putus");
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
    }

    // ---------------------------------------------------------------- Zoom

    [Fact]
    public void Kontrol_awal_zoom_1_0x_senter_mati_dan_belum_siap()
    {
        var rig = new Rig(ready: false);
        Assert.Equal(CameraControlState.None, rig.Control.State);
        Assert.Equal(1.0, rig.Control.State.NativeZoom);
        Assert.False(rig.Control.State.TorchOn);
        Assert.False(rig.Control.State.Ready);
    }

    [Fact]
    public async Task Zoom_native_mengirim_langkah_yang_tepat_dan_melaporkan_nilai_aktual()
    {
        var rig = new Rig();
        var actual = await rig.Control.SetNativeZoomAsync(1.5, default);
        var expectedSteps = ZoomMath.NativeIndex(1.5, ZoomMath.MaxNativeIndex(10.0));
        Assert.Equal(7, expectedSteps);
        Assert.Equal(Enumerable.Repeat((byte)19, expectedSteps).ToArray(), rig.Phone.Written);
        Assert.Equal(ZoomMath.NativeRatio(7), actual, 4);
        Assert.Equal(actual, rig.Control.State.NativeZoom, 6);
    }

    [Fact]
    public async Task Reset_ke_1_0x_mengirim_zoom_out_dan_mengembalikan_gambar_awal()
    {
        var rig = new Rig();
        await rig.Control.SetNativeZoomAsync(2.0, default);
        var after = await rig.Control.SetNativeZoomAsync(1.0, default);
        Assert.Equal(1.0, after, 6);
        Assert.Equal(1.0, rig.Control.State.NativeZoom, 6);
        Assert.Equal((byte)20, rig.Phone.Written[^1]);
    }

    [Fact]
    public async Task Zoom_di_atas_batas_kamera_dijepit_ke_tingkat_tertinggi_yang_bisa_dicapai()
    {
        var rig = new Rig(cameraMax: 2.0);
        var actual = await rig.Control.SetNativeZoomAsync(5.0, default);
        var max = ZoomMath.NativeMaxReachable(2.0);
        Assert.Equal(max, actual, 4);
        Assert.True(actual <= 2.0 && actual > 1.9);
        Assert.Equal(ZoomMath.MaxNativeIndex(2.0), rig.Phone.Written.Length);
        Assert.Equal(max, rig.Control.State.NativeZoomMax, 6);
    }

    [Fact]
    public async Task Zoom_di_bawah_1_0x_dijepit_ke_1_0x_tanpa_mengirim_apa_pun()
    {
        var rig = new Rig();
        Assert.Equal(1.0, await rig.Control.SetNativeZoomAsync(0.3, default), 6);
        Assert.Empty(rig.Phone.Written);
    }

    [Fact]
    public async Task Kamera_tanpa_zoom_native_menolak_dan_pemanggil_beralih_ke_zoom_digital()
    {
        var rig = new Rig(cameraMax: 1.0);
        Assert.False(rig.Control.State.NativeZoomAvailable);
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetNativeZoomAsync(2.0, default));
        Assert.Equal(StreamFailure.Unsupported, ex.Kind);
        Assert.Empty(rig.Phone.Written);
    }

    [Fact]
    public async Task Zoom_tanpa_konfirmasi_ponsel_gagal_dengan_pesan_jelas()
    {
        var rig = new Rig();
        rig.Phone.SilentZoom = true;
        var ex = await Assert.ThrowsAsync<StreamingException>(() => rig.Control.SetNativeZoomAsync(2.0, default));
        Assert.Equal(StreamFailure.ControlFailed, ex.Kind);
    }

    [Fact]
    public async Task Geser_slider_cepat_digabung_target_terbaru_menang_tanpa_perintah_usang()
    {
        var rig = new Rig();
        rig.Phone.WriteDelay = TimeSpan.FromMilliseconds(40);   // permintaan pertama masih berjalan ketika yang berikutnya tiba
        var first = rig.Control.SetNativeZoomAsync(3.0, default);
        await Task.Delay(10);
        var second = rig.Control.SetNativeZoomAsync(2.0, default);
        var third = rig.Control.SetNativeZoomAsync(1.5, default);
        await Task.WhenAll(first, second, third);

        var finalIndex = ZoomMath.NativeIndex(1.5, ZoomMath.MaxNativeIndex(10.0));
        Assert.Equal(ZoomMath.NativeRatio(finalIndex), rig.Control.State.NativeZoom, 4);
        // Hanya dua gelombang perintah: naik ke 3,0x (permintaan pertama sudah berjalan) lalu turun langsung ke target terbaru (1,5x);
        // 2,0x yang usang tidak pernah dikejar.
        var up = ZoomMath.NativeIndex(3.0, 99);
        Assert.Equal(up + (up - finalIndex), rig.Phone.Written.Length);
        Assert.Equal(1.5, rig.Control.State.NativeZoom, 1);
    }
}
