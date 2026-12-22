using IDCam.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

public class CameraStreamerTests
{
    // SPS 1280x720 + PPS + sedikit data slice (tipe 5) agar ada "isi video".
    private static readonly byte[] Video = Convert.FromHexString(
        "000000016742c01fda014016ec0440000003004000000f23c60ca8" + "0000000168ce3c80" + "0000000165" + new string('a', 400));

    private static CameraStreamRequest Request(StreamResolution res = StreamResolution.P1080)
        => new("SERIAL123", CameraFacing.Back, res, 30);

    private static CameraStreamer Create(FakeStreamAdb adb, FakeDecoderFactory? decoders = null)
        => new(adb, new FakeServerFile(), decoders ?? new FakeDecoderFactory(), NullLogger<CameraStreamer>.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rasio_tidak_tersedia_hanya_memakai_crop_jika_diizinkan(bool allowCrop)
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device)
        {
            ServerExitsWhen = args => args.Contains("camera_ar=1:1"),
            ServerOutputOnExit = new[] { "Could not select camera size" }
        };
        await using var streamer = Create(adb);
        var request = Request() with { Aspect = PreviewAspect.Ratio1x1, AllowAspectCropFallback = allowCrop };
        if (allowCrop)
        {
            await streamer.StartAsync(request);
            Assert.True(streamer.Status.AspectFallback);
            Assert.Contains("camera_ar=sensor", adb.LastServerArguments!);
            Assert.Equal(2, adb.PushCount);
        }
        else
        {
            var error = await Assert.ThrowsAsync<StreamingException>(() => streamer.StartAsync(request));
            Assert.Equal(StreamFailure.Unsupported, error.Kind);
            Assert.Equal(1, adb.PushCount);
        }
    }

    [Fact]
    public async Task Full_mengikuti_layar_dan_mencoba_sumber_sensor_jika_tidak_tersedia()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device)
        {
            ServerExitsWhen = args => args.Contains("camera_ar=20:9"),
            ServerOutputOnExit = new[] { "Could not select camera size" }
        };
        await using var streamer = Create(adb);
        await streamer.StartAsync(Request() with { Aspect = PreviewAspect.Native });
        Assert.Equal(new IDCam.Streaming.H264.VideoDimensions(2400, 1080), streamer.Status.DisplaySize);
        Assert.True(streamer.Status.AspectFallback);
        Assert.Contains("camera_ar=sensor", adb.LastServerArguments!);
    }

    [Fact]
    public async Task Jalur_normal_streaming_aktif_setelah_gambar_pertama_lalu_berhenti_bersih()
    {
        await using var device = new FakeDevice { Payload = Video, ChunkSize = 64 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        var frames = 0;
        streamer.FrameReady += (_, w, h) => { Interlocked.Increment(ref frames); };
        var states = new List<StreamState>();
        streamer.StatusChanged += (_, s) => { lock (states) states.Add(s.State); };

        await streamer.StartAsync(Request());

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.True(frames >= 1);
        Assert.Equal(1280, streamer.Status.Source!.Value.Width);
        Assert.Equal(720, streamer.Status.Source!.Value.Height);
        Assert.Contains("camera_ar=16:9", adb.LastServerArguments!);
        Assert.Contains("max_size=1920", adb.LastServerArguments!);

        await streamer.StopAsync();

        Assert.Equal(StreamState.Idle, streamer.Status.State);
        Assert.True(adb.Server!.Killed);
        Assert.Contains("remove-forward", adb.Log);
        Assert.Contains("remove-server", adb.Log);
        Assert.Equal(new[] { StreamState.Starting, StreamState.Streaming, StreamState.Stopping, StreamState.Idle }, states.Distinct().ToArray());
    }

    [Fact]
    public async Task Koneksi_pertama_ditolak_adb_lalu_dicoba_lagi_sampai_server_siap()
    {
        await using var device = new FakeDevice { Payload = Video, RejectFirst = 3 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Request());

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.True(device.Connections >= 4);
        Assert.Equal(1, adb.PushCount);   // retry soket tidak mengulang push
    }

    [Fact]
    public async Task Server_langsung_berhenti_menurunkan_resolusi_lalu_gagal_dengan_pesan_jelas()
    {
        await using var device = new FakeDevice();
        var adb = new FakeStreamAdb(device) { ServerExitsImmediately = true };
        await using var streamer = Create(adb);

        var ex = await Assert.ThrowsAsync<StreamingException>(() => streamer.StartAsync(Request(StreamResolution.P1080)));

        Assert.Equal(StreamFailure.ServerExited, ex.Kind);
        Assert.Equal(2, adb.PushCount);                  // 1080p lalu 720p
        Assert.Equal(StreamState.Failed, streamer.Status.State);
        Assert.Equal(ex.Message, streamer.Status.Message);
        Assert.Equal(2, adb.Log.Count(l => l == "remove-server"));   // tiap percobaan dibersihkan
    }

    [Fact]
    public async Task Decoder_tidak_ada_gagal_cepat_sebelum_menyentuh_ponsel()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb, new FakeDecoderFactory { Available = false });

        var ex = await Assert.ThrowsAsync<StreamingException>(() => streamer.StartAsync(Request()));

        Assert.Equal(StreamFailure.DecoderNotFound, ex.Kind);
        Assert.Empty(adb.Log);
    }

    [Fact]
    public async Task Koneksi_putus_di_tengah_streaming_menjadi_Failed_dan_membersihkan_ponsel()
    {
        await using var device = new FakeDevice { Payload = Video, KeepOpenAfterPayload = false };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        var failed = new TaskCompletionSource<StreamStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        streamer.StatusChanged += (_, s) => { if (s.State == StreamState.Failed) failed.TrySetResult(s); };

        await streamer.StartAsync(Request());
        var status = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("terputus", status.Message);
        await Task.Delay(200);
        Assert.True(adb.Server!.Killed);
        Assert.Contains("remove-forward", adb.Log);
    }

    [Fact]
    public async Task Start_dua_kali_adalah_restart_tanpa_sisa_proses()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Request());
        var first = adb.Server!;
        await streamer.StartAsync(Request(StreamResolution.P720));

        Assert.True(first.Killed);
        Assert.False(adb.Server!.Killed);
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Contains("max_size=1280", adb.LastServerArguments!);
    }

    [Fact]
    public async Task Pembatalan_saat_start_kembali_ke_Idle_dan_membersihkan()
    {
        await using var device = new FakeDevice();          // tidak pernah mengirim video
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streamer.StartAsync(Request(), cts.Token));

        Assert.Equal(StreamState.Idle, streamer.Status.State);
        Assert.True(adb.Server!.Killed);
        Assert.Contains("remove-server", adb.Log);
    }

    [Fact]
    public async Task Stop_tanpa_sesi_aman_dipanggil_berulang()
    {
        await using var device = new FakeDevice();
        await using var streamer = Create(new FakeStreamAdb(device));
        await streamer.StopAsync();
        await streamer.StopAsync();
        Assert.Equal(StreamState.Idle, streamer.Status.State);
    }

    // ------------------------------------------------------------------ Pergantian kamera depan/belakang

    private static CameraStreamRequest Req(CameraFacing camera, StreamResolution res = StreamResolution.P1080, int fps = 30)
        => new("SERIAL123", camera, res, fps);

    private static bool IsFront(IReadOnlyList<string> args) => args.Contains("camera_facing=front");

    [Fact]
    public async Task Ganti_belakang_ke_depan_saat_streaming_tetap_Streaming_dan_sesi_lama_ditutup()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Req(CameraFacing.Back));
        var first = adb.Server!;
        var states = new List<StreamStatus>();
        streamer.StatusChanged += (_, s) => { lock (states) states.Add(s); };

        await streamer.SwitchCameraAsync(CameraFacing.Front);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.True(first.Killed);
        Assert.False(adb.Server!.Killed);
        Assert.Equal(2, adb.Servers.Count);
        Assert.Contains("camera_facing=back", adb.ServerArguments[0]);
        Assert.Contains("camera_facing=front", adb.ServerArguments[1]);
        Assert.Contains("remove-forward", adb.Log);   // sumber daya sesi lama dibersihkan
        Assert.Equal(1, adb.MaxConcurrentServers);
    }

    [Fact]
    public async Task Ganti_depan_ke_belakang_saat_streaming()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Req(CameraFacing.Front));
        await streamer.SwitchCameraAsync(CameraFacing.Back);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.True(IsFront(adb.ServerArguments[0]));
        Assert.Contains("camera_facing=back", adb.ServerArguments[1]);
        Assert.True(adb.Servers[0].Killed);
        Assert.False(adb.Servers[1].Killed);
    }

    [Fact]
    public async Task Ganti_kamera_berulang_kali_tidak_menyisakan_sesi_atau_proses()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Req(CameraFacing.Back));
        for (var i = 0; i < 6; i++)
            await streamer.SwitchCameraAsync(i % 2 == 0 ? CameraFacing.Front : CameraFacing.Back);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(7, adb.Servers.Count);
        Assert.All(adb.Servers.Take(6), p => Assert.True(p.Killed));
        Assert.False(adb.Servers[6].Killed);
        Assert.Equal(1, adb.MaxConcurrentServers);
        Assert.Equal(6, adb.Log.Count(l => l == "remove-forward"));
        Assert.Equal(6, adb.Log.Count(l => l == "remove-server"));

        await streamer.StopAsync();
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(7, adb.Log.Count(l => l == "remove-server"));
    }

    [Fact]
    public async Task Pergantian_yang_beruntun_tidak_pernah_membuat_sesi_ganda_dan_yang_usang_dilewati()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        // Depan, Belakang, Depan, Belakang, Depan ditekan beruntun: yang pertama berjalan, yang tengah usang, yang terakhir = kamera yang sudah aktif.
        var calls = new[]
        {
            streamer.SwitchCameraAsync(CameraFacing.Front), streamer.SwitchCameraAsync(CameraFacing.Back),
            streamer.SwitchCameraAsync(CameraFacing.Front), streamer.SwitchCameraAsync(CameraFacing.Back),
            streamer.SwitchCameraAsync(CameraFacing.Front)
        };
        await Task.WhenAll(calls);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(1, adb.MaxConcurrentServers);
        Assert.Equal(2, adb.Servers.Count);   // sesi awal + satu pergantian
        Assert.True(IsFront(adb.ServerArguments[^1]));
    }

    [Fact]
    public async Task Pilihan_terbaru_menang_bila_berbeda_dari_yang_sedang_diproses()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        var first = streamer.SwitchCameraAsync(CameraFacing.Front);
        var second = streamer.SwitchCameraAsync(CameraFacing.Back);
        await Task.WhenAll(first, second);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(1, adb.MaxConcurrentServers);
        Assert.Equal(3, adb.Servers.Count);   // Belakang -> Depan -> Belakang, berurutan
        Assert.Contains("camera_facing=back", adb.ServerArguments[^1]);
        Assert.False(adb.Servers[^1].Killed);
        Assert.All(adb.Servers.Take(2), p => Assert.True(p.Killed));
    }

    [Fact]
    public async Task Memilih_kamera_yang_sama_atau_tanpa_sesi_tidak_melakukan_apa_apa()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.SwitchCameraAsync(CameraFacing.Front);   // belum ada sesi
        Assert.Empty(adb.Log);
        Assert.Equal(StreamState.Idle, streamer.Status.State);

        await streamer.StartAsync(Req(CameraFacing.Back));
        var before = adb.Log.Count;
        await streamer.SwitchCameraAsync(CameraFacing.Back);    // sudah kamera belakang
        Assert.Equal(before, adb.Log.Count);
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
    }

    [Fact]
    public async Task Status_tidak_pernah_menjadi_mati_selama_pergantian_kamera()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        var states = new List<StreamStatus>();
        streamer.StatusChanged += (_, s) => { lock (states) states.Add(s); };
        await streamer.SwitchCameraAsync(CameraFacing.Front);
        await streamer.SwitchCameraAsync(CameraFacing.Back);

        lock (states)
        {
            Assert.NotEmpty(states);
            Assert.All(states, s => Assert.True(s.IsCameraOn, $"status {s.State} dianggap kamera mati"));
            Assert.DoesNotContain(states, s => s.State is StreamState.Idle or StreamState.Starting or StreamState.Stopping or StreamState.Failed);
            Assert.Contains(states, s => s.State == StreamState.Switching);
        }
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
    }

    [Theory]
    [InlineData(StreamState.Streaming, true)]
    [InlineData(StreamState.Switching, true)]
    [InlineData(StreamState.Idle, false)]
    [InlineData(StreamState.Starting, false)]
    [InlineData(StreamState.Stopping, false)]
    [InlineData(StreamState.Failed, false)]
    public void IsCameraOn_hanya_untuk_Streaming_dan_Switching(StreamState state, bool expected)
        => Assert.Equal(expected, new StreamStatus(state).IsCameraOn);

    [Fact]
    public async Task Gambar_terlambat_dari_sesi_lama_tidak_sampai_ke_preview()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        var decoders = new FakeDecoderFactory();
        await using var streamer = Create(adb, decoders);

        var frames = 0;
        streamer.FrameReady += (_, _, _) => Interlocked.Increment(ref frames);

        await streamer.StartAsync(Req(CameraFacing.Back));
        await streamer.SwitchCameraAsync(CameraFacing.Front);
        Assert.Equal(2, decoders.Created.Count);
        Assert.True(decoders.Created[0].Disposed);

        await Task.Delay(100);                                   // biarkan sisa data sesi baru selesai diproses
        var before = Volatile.Read(ref frames);
        decoders.Created[0].EmitFrame();                         // decoder lama masih sempat mengeluarkan gambar
        Assert.Equal(before, Volatile.Read(ref frames));

        decoders.Created[1].EmitFrame();                         // decoder sesi baru tetap sampai
        Assert.Equal(before + 1, Volatile.Read(ref frames));
    }

    [Fact]
    public async Task Kamera_tujuan_gagal_dibuka_menjadi_Failed_dengan_pesan_jelas_dan_tanpa_sisa()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device) { ServerExitsWhen = IsFront };
        await using var streamer = Create(adb);

        await streamer.StartAsync(Req(CameraFacing.Back));
        var ex = await Assert.ThrowsAsync<StreamingException>(() => streamer.SwitchCameraAsync(CameraFacing.Front));

        Assert.Equal(StreamFailure.ServerExited, ex.Kind);
        Assert.Contains("depan", ex.Message);
        Assert.Equal(StreamState.Failed, streamer.Status.State);
        Assert.Equal(ex.Message, streamer.Status.Message);
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(adb.PushCount, adb.Log.Count(l => l == "remove-server"));
        Assert.Equal(1, adb.MaxConcurrentServers);

        // Setelah gagal tidak ada sesi: Switch berikutnya tidak menyalakan kamera diam-diam; Start tetap bisa.
        var count = adb.Servers.Count;
        await streamer.SwitchCameraAsync(CameraFacing.Back);
        Assert.Equal(count, adb.Servers.Count);
        Assert.Equal(StreamState.Failed, streamer.Status.State);

        await streamer.StartAsync(Req(CameraFacing.Back));
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
    }

    [Fact]
    public async Task Perangkat_terputus_saat_pergantian_gagal_tanpa_crash_dan_membersihkan()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        device.KeepOpenAfterPayload = false;      // sesi baru: aliran putus tepat setelah data awal
        var failed = new TaskCompletionSource<StreamStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        streamer.StatusChanged += (_, s) => { if (s.State == StreamState.Failed) failed.TrySetResult(s); };

        try { await streamer.SwitchCameraAsync(CameraFacing.Front); }   // bisa lolos (gambar pertama sempat tiba) lalu putus, atau gagal langsung
        catch (StreamingException) { /* kegagalan yang dilaporkan lewat exception juga sah */ }
        var status = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(StreamState.Failed, status.State);
        await Task.Delay(200);
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(1, adb.MaxConcurrentServers);
    }

    [Fact]
    public async Task Pembatalan_saat_pergantian_kembali_ke_Idle_dan_membersihkan_kedua_sesi()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        device.Payload = Array.Empty<byte>();     // kamera baru tidak pernah mengirim video
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streamer.SwitchCameraAsync(CameraFacing.Front, cts.Token));

        Assert.Equal(StreamState.Idle, streamer.Status.State);
        Assert.Equal(2, adb.Servers.Count);
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(2, adb.Log.Count(l => l == "remove-server"));
        Assert.Equal(1, adb.MaxConcurrentServers);
    }

    [Fact]
    public async Task Stop_membatalkan_pergantian_yang_masih_antre_dan_tidak_menyalakan_kamera_lagi()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));

        var running = streamer.SwitchCameraAsync(CameraFacing.Front);
        var queued = streamer.SwitchCameraAsync(CameraFacing.Back);
        var stop = streamer.StopAsync();
        await Task.WhenAll(running, queued, stop);

        Assert.Equal(StreamState.Idle, streamer.Status.State);
        Assert.Equal(2, adb.Servers.Count);       // yang antre tidak pernah dijalankan
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(1, adb.MaxConcurrentServers);
    }

    [Fact]
    public async Task Dispose_setelah_pergantian_membersihkan_sesi_terakhir()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        var streamer = Create(adb);
        await streamer.StartAsync(Req(CameraFacing.Back));
        await streamer.SwitchCameraAsync(CameraFacing.Front);

        await streamer.DisposeAsync();

        Assert.Equal(StreamState.Idle, streamer.Status.State);
        Assert.All(adb.Servers, p => Assert.True(p.Killed));
        Assert.Equal(2, adb.Log.Count(l => l == "remove-server"));
    }

    [Fact]
    public async Task Ganti_kamera_mempertahankan_resolusi_dan_fps_sesi_aktif()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        await streamer.StartAsync(Req(CameraFacing.Back, StreamResolution.P720, 60));
        await streamer.SwitchCameraAsync(CameraFacing.Front);

        Assert.Contains("max_size=1280", adb.ServerArguments[1]);
        Assert.Contains("camera_fps=60", adb.ServerArguments[1]);
        Assert.Contains("camera_facing=front", adb.ServerArguments[1]);
    }

    [Fact]
    public async Task Perubahan_fps_dan_resolusi_tetap_lewat_restart_Start()
    {
        await using var device = new FakeDevice { Payload = Video };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        var states = new List<StreamState>();
        streamer.StatusChanged += (_, s) => { lock (states) states.Add(s.State); };

        await streamer.StartAsync(Req(CameraFacing.Back, StreamResolution.P1080, 30));
        await streamer.StartAsync(Req(CameraFacing.Back, StreamResolution.P1080, 60));

        Assert.Equal(2, adb.Servers.Count);
        Assert.True(adb.Servers[0].Killed);
        Assert.Contains("camera_fps=60", adb.ServerArguments[1]);
        lock (states)
        {
            Assert.Contains(StreamState.Stopping, states);     // restart biasa melewati Stopping/Starting
            Assert.DoesNotContain(StreamState.Switching, states);
        }
    }

    [Fact]
    public async Task SessionClosed_dipicu_setelah_setiap_sesi_ditutup_dan_tidak_ada_gambar_sesudahnya()
    {
        await using var device = new FakeDevice { Payload = Video, ChunkSize = 64 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);

        var closed = 0;
        var framesAtClose = new List<int>();
        var frames = 0;
        streamer.FrameReady += (_, _, _) => Interlocked.Increment(ref frames);
        streamer.SessionClosed += (_, _) => { Interlocked.Increment(ref closed); lock (framesAtClose) framesAtClose.Add(Volatile.Read(ref frames)); };

        await streamer.StartAsync(Request());
        await streamer.StartAsync(Request());      // restart: sesi pertama ditutup
        Assert.Equal(1, closed);

        await streamer.StopAsync();
        Assert.Equal(2, closed);
        var afterStop = Volatile.Read(ref frames);
        await Task.Delay(100);
        Assert.Equal(afterStop, Volatile.Read(ref frames));   // tidak ada gambar baru setelah sesi ditutup
        lock (framesAtClose) Assert.Equal(afterStop, framesAtClose[^1]);
    }

    [Fact]
    public async Task SessionClosed_dipicu_saat_pergantian_kamera()
    {
        await using var device = new FakeDevice { Payload = Video, ChunkSize = 64 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = Create(adb);
        var closed = 0;
        streamer.SessionClosed += (_, _) => Interlocked.Increment(ref closed);

        await streamer.StartAsync(Request());
        await streamer.SwitchCameraAsync(CameraFacing.Front);
        Assert.Equal(1, closed);                   // sesi belakang ditutup sebelum sesi depan berjalan
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
    }
}
