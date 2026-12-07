using IDCam.Adb.Process;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Device;
using IDCam.Streaming.H264;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

public class ServerFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "idcam-tests-" + Guid.NewGuid().ToString("N"));

    public ServerFileTests() => Directory.CreateDirectory(Path.Combine(_dir, "tools", "scrcpy"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task Berkas_hilang_dilaporkan_dengan_petunjuk_lokasi()
    {
        var ex = await Assert.ThrowsAsync<StreamingException>(() => new ScrcpyServerFile(_dir).ResolveVerifiedAsync(default));
        Assert.Equal(StreamFailure.ServerFileMissing, ex.Kind);
        Assert.Contains("tools", ex.Message);
    }

    [Fact]
    public async Task Berkas_dengan_checksum_salah_ditolak()
    {
        await File.WriteAllBytesAsync(Path.Combine(_dir, "tools", "scrcpy", ScrcpyConstants.ServerFileName), new byte[] { 1, 2, 3 });
        var ex = await Assert.ThrowsAsync<StreamingException>(() => new ScrcpyServerFile(_dir).ResolveVerifiedAsync(default));
        Assert.Equal(StreamFailure.ServerFileCorrupt, ex.Kind);
    }

    [Fact]
    public void Konstanta_hash_berbentuk_sha256_hex()
    {
        Assert.Equal(64, ScrcpyConstants.ServerSha256.Length);
        Assert.True(ScrcpyConstants.ServerSha256.All(Uri.IsHexDigit));
        Assert.Equal("scrcpy-server-v" + ScrcpyConstants.Version, ScrcpyConstants.ServerFileName);
    }
}

public class FfmpegLocatorTests
{
    [Fact]
    public void Folder_tools_didahulukan_dari_PATH()
    {
        var existing = new HashSet<string> { Path.Combine("/app", "tools", "ffmpeg", "ffmpeg"), Path.Combine("/usr/bin", "ffmpeg") };
        var locator = new FfmpegLocator("/app", _ => "/usr/bin", existing.Contains, "ffmpeg");
        Assert.Equal(Path.Combine("/app", "tools", "ffmpeg", "ffmpeg"), locator.Locate());
    }

    [Fact]
    public void Jatuh_ke_PATH_lalu_null()
    {
        var existing = new HashSet<string> { Path.Combine("/usr/bin", "ffmpeg") };
        Assert.Equal(Path.Combine("/usr/bin", "ffmpeg"), new FfmpegLocator("/app", _ => "/opt" + Path.PathSeparator + "/usr/bin", existing.Contains, "ffmpeg").Locate());
        Assert.Null(new FfmpegLocator("/app", _ => "/opt", _ => false, "ffmpeg").Locate());
        Assert.Null(new FfmpegLocator("/app", _ => null, _ => false, "ffmpeg").Locate());
    }

    [Fact]
    public void Argumen_decoder_hanya_memakai_scale_bila_ukuran_berbeda()
    {
        var src = new VideoDimensions(1920, 1080);
        var same = FfmpegProcessDecoder.BuildArguments(src, src);
        Assert.DoesNotContain("-vf", same);
        Assert.Equal("pipe:1", same[^1]);

        var scaled = FfmpegProcessDecoder.BuildArguments(src, new VideoDimensions(1280, 720));
        var i = scaled.ToList().IndexOf("-vf");
        Assert.True(i >= 0);
        Assert.Equal("scale=1280:720:flags=fast_bilinear", scaled[i + 1]);
        Assert.Contains("bgra", scaled);
        Assert.Contains("rawvideo", scaled);
        var fpsMode = scaled.ToList().IndexOf("-fps_mode");
        Assert.True(fpsMode >= 0);
        Assert.Equal("passthrough", scaled[fpsMode + 1]);
        Assert.Contains("-flush_packets", scaled);

        var accelerated = FfmpegProcessDecoder.BuildArguments(src, src, useHardwareAcceleration: true);
        var hw = accelerated.ToList().IndexOf("-hwaccel");
        Assert.True(hw >= 0);
        Assert.Equal("auto", accelerated[hw + 1]);
    }
}

public class StreamAdbTests
{
    private static (StreamAdb Adb, FakeRunner Runner) Create(Func<string[], ProcessResult>? handler = null)
    {
        var runner = new FakeRunner();
        if (handler is not null) runner.Handler = handler;
        return (new StreamAdb(new FixedAdbLocator(), runner, new ProcessHost(), NullLogger<StreamAdb>.Instance), runner);
    }

    [Fact]
    public async Task Forward_membaca_port_dari_keluaran_adb()
    {
        var (adb, runner) = Create(_ => new ProcessResult(0, "41234\n", "", false));
        var port = await adb.ForwardAsync("ABC123", "scrcpy_0000002a", default);
        Assert.Equal(41234, port);
        Assert.Equal(new[] { "-s", "ABC123", "forward", "tcp:0", "localabstract:scrcpy_0000002a" }, runner.Calls.Single());
    }

    [Fact]
    public async Task Forward_dengan_keluaran_aneh_atau_gagal_dilaporkan()
    {
        var (bad, _) = Create(_ => new ProcessResult(0, "oops", "", false));
        await Assert.ThrowsAsync<StreamingException>(() => bad.ForwardAsync("ABC123", "x", default));
        var (failed, _) = Create(_ => new ProcessResult(1, "", "error", false));
        await Assert.ThrowsAsync<StreamingException>(() => failed.ForwardAsync("ABC123", "x", default));
        var (timedOut, _) = Create(_ => new ProcessResult(-1, "", "", true));
        await Assert.ThrowsAsync<StreamingException>(() => timedOut.ForwardAsync("ABC123", "x", default));
    }

    [Fact]
    public async Task Push_memakai_serial_dan_lokasi_khusus_IDCam()
    {
        var (adb, runner) = Create();
        await adb.PushServerAsync("192.168.1.5:37000", "C:\\tools\\scrcpy-server", default);
        var call = runner.Calls.Single();
        Assert.Equal(new[] { "-s", "192.168.1.5:37000", "push", "C:\\tools\\scrcpy-server", ScrcpyConstants.DeviceJarPath }, call);
    }

    [Fact]
    public async Task Serial_berbahaya_ditolak_tanpa_memanggil_adb()
    {
        var (adb, runner) = Create();
        var ex = await Assert.ThrowsAsync<StreamingException>(() => adb.PushServerAsync("-e; rm -rf /", "x", default));
        Assert.Equal(StreamFailure.InvalidRequest, ex.Kind);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Pembersihan_tidak_melempar_walau_adb_gagal()
    {
        var (adb, _) = Create(_ => new ProcessResult(1, "", "error: closed", false));
        await adb.RemoveForwardAsync("ABC123", 5000);
        await adb.RemoveServerFileAsync("ABC123");
    }
}

public class FfmpegIntegrationTests
{
    /// <summary>Hanya berjalan bila ffmpeg tersedia (tools\ffmpeg atau PATH); bila tidak, lewat tanpa memeriksa apa pun.</summary>
    [Fact]
    public async Task Aliran_H264_nyata_menjadi_gambar_BGRA_berukuran_preview()
    {
        var ffmpeg = new FfmpegLocator().Locate();
        if (ffmpeg is null) return;

        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "test_640x480.h264");
        if (!File.Exists(path)) return;
        var data = await File.ReadAllBytesAsync(path);

        Assert.True(SpsParser.TryFindDimensions(data, out var source));
        Assert.Equal(new VideoDimensions(640, 480), source);

        var frames = 0;
        var wrongSize = 0;
        var factory = new FfmpegDecoderFactory(new FfmpegLocator(), NullLoggerFactory.Instance);
        await using (var decoder = factory.Create(source, 320, (bgra, w, h) =>
        {
            Interlocked.Increment(ref frames);
            if (w != 320 || h != 240 || bgra.Length != 320 * 240 * 4) Interlocked.Increment(ref wrongSize);
        }))
        {
            Assert.Equal(new VideoDimensions(320, 240), decoder.OutputSize);
            for (var offset = 0; offset < data.Length; offset += 8192)
                await decoder.WriteAsync(data.AsMemory(offset, Math.Min(8192, data.Length - offset)), default);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Volatile.Read(ref frames) < 30 && DateTime.UtcNow < deadline) await Task.Delay(50);
        }

        Assert.Equal(0, wrongSize);
        Assert.True(frames >= 30, $"hanya {frames} gambar ter-decode");
    }

    [Fact]
    public async Task CameraStreamer_dengan_ffmpeg_nyata_dari_ponsel_palsu()
    {
        if (new FfmpegLocator().Locate() is null) return;
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "test_640x480.h264");
        if (!File.Exists(path)) return;

        await using var device = new FakeDevice { Payload = await File.ReadAllBytesAsync(path), ChunkSize = 1500 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = new CameraStreamer(adb, new FakeServerFile(),
            new FfmpegDecoderFactory(new FfmpegLocator(), NullLoggerFactory.Instance), NullLogger<CameraStreamer>.Instance);

        var frames = 0;
        var sizes = new System.Collections.Concurrent.ConcurrentBag<(int, int)>();
        streamer.FrameReady += (_, w, h) => { Interlocked.Increment(ref frames); sizes.Add((w, h)); };

        await streamer.StartAsync(new CameraStreamRequest("SERIAL123", IDCam.Core.Settings.CameraFacing.Back, IDCam.Core.Settings.StreamResolution.P720, 30) { PreviewMaxWidth = 320 });

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(new VideoDimensions(640, 480), streamer.Status.Source!.Value);
        Assert.Equal(new VideoDimensions(320, 240), streamer.Status.Output!.Value);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref frames) < 40 && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(frames >= 40, $"hanya {frames} gambar");
        Assert.True(sizes.All(x => x == (320, 240)));
    }
}
