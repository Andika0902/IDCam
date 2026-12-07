using IDCam.Core.Settings;
using IDCam.Streaming.Processing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

/// <summary>Saklar utama Filter di <see cref="FramePipeline"/>: OFF melewati seluruh filter, nilai slider tidak hilang, dan tidak menyentuh stream.</summary>
public class FilterMasterSwitchTests
{
    private const int W = 8, H = 6;

    private readonly object _gate = new();

    private static readonly FilterSettings Chosen = new() { Brightness = 40, Contrast = 130, Saturation = 150, Temperature = 25, Sharpness = 30, Gamma = 1.3 };

    /// <summary>Gambar gradien berisi nilai berbeda-beda agar setiap filter punya efek yang terlihat; alpha ikut menandai nomor gambar.</summary>
    private static byte[] Frame(byte alpha = 255)
    {
        var img = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                img[i] = (byte)(x * 30 + 10);
                img[i + 1] = (byte)(y * 40 + 20);
                img[i + 2] = (byte)((x + y) * 18 + 30);
                img[i + 3] = alpha;
            }
        return img;
    }

    private static byte[] Expected(byte[] src, FilterSettings filters, double zoom = 1.0)
    {
        var dst = new byte[src.Length];
        new FrameProcessor().Process(src, W, H, filters, zoom, dst);
        return dst;
    }

    private static async Task<bool> WaitFor(Func<bool> cond, int ms = 3000)
    {
        var until = Environment.TickCount64 + ms;
        while (!cond() && Environment.TickCount64 < until) await Task.Delay(5);
        return cond();
    }

    // ---- 1. default OFF

    [Fact]
    public void Filter_default_OFF_walau_nilai_slider_sudah_dipilih()
    {
        using var pipe = new FramePipeline((_, _, _) => { });
        Assert.False(pipe.FiltersEnabled);
        Assert.True(pipe.IsIdentity);

        pipe.Filters = Chosen;

        Assert.False(pipe.FiltersEnabled);
        Assert.True(pipe.IsIdentity);                       // nilai disimpan, tetapi belum dipakai
        Assert.Equal(Chosen, pipe.Filters);
        Assert.True(pipe.EffectiveFilters.IsDefault);
    }

    // ---- 2. OFF: tidak ada pemrosesan efek

    [Fact]
    public void Saat_OFF_gambar_diteruskan_apa_adanya_tanpa_salinan_pemrosesan_atau_pindah_thread()
    {
        byte[]? got = null; int? thread = null;
        using var pipe = new FramePipeline((px, _, _) => { got = px.ToArray(); thread = Environment.CurrentManagedThreadId; });
        pipe.Filters = Chosen;                              // semua enam filter bernilai tidak netral
        var src = Frame();

        pipe.Submit(src, W, H);

        Assert.Equal(src, got);                             // brightness/contrast/saturation/temperature/sharpness/gamma tidak diterapkan
        Assert.NotEqual(Expected(src, Chosen), got);        // (memastikan nilai yang dipilih memang akan mengubah gambar bila ON)
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Equal(0, pipe.Processed);                    // pemrosesan benar-benar dilewati, bukan hanya hasilnya yang kebetulan sama
    }

    [Fact]
    public void Saat_OFF_nilai_slider_boleh_berubah_tetapi_gambar_tetap_asli()
    {
        byte[]? got = null;
        using var pipe = new FramePipeline((px, _, _) => got = px.ToArray());
        var src = Frame();
        pipe.Filters = new FilterSettings { Brightness = 10 };
        pipe.Filters = new FilterSettings { Brightness = 80, Gamma = 0.6 };

        pipe.Submit(src, W, H);

        Assert.Equal(src, got);
        Assert.Equal(0, pipe.Processed);
        Assert.Equal(80, pipe.Filters.Brightness);          // konfigurasi tetap disiapkan
    }

    // ---- 3. ON memakai nilai yang dipilih

    [Fact]
    public async Task Saat_ON_gambar_diproses_dengan_nilai_slider_yang_sedang_dipilih()
    {
        byte[]? got = null;
        using var pipe = new FramePipeline((px, _, _) => { lock (_gate) got = px.ToArray(); });
        var src = Frame();
        pipe.Filters = Chosen;
        pipe.FiltersEnabled = true;

        pipe.Submit(src, W, H);

        Assert.True(await WaitFor(() => { lock (_gate) return got is not null; }));
        lock (_gate) Assert.Equal(Expected(src, Chosen), got);
        Assert.True(pipe.Processed >= 1);

        // Nilai diganti saat ON: gambar berikutnya memakai nilai baru.
        var other = new FilterSettings { Brightness = -50, Saturation = 20 };
        lock (_gate) got = null;
        pipe.Filters = other;
        pipe.Submit(src, W, H);
        Assert.True(await WaitFor(() => { lock (_gate) return got is not null; }));
        lock (_gate) Assert.Equal(Expected(src, other), got);
    }

    // ---- 4. OFF lalu ON tidak menghapus nilai

    [Fact]
    public async Task Mematikan_dan_menyalakan_lagi_tidak_menghapus_nilai_dan_ON_memakai_nilai_terakhir()
    {
        var delivered = new List<byte[]>();
        using var pipe = new FramePipeline((px, _, _) => { lock (delivered) delivered.Add(px.ToArray()); });
        var src = Frame();
        pipe.Filters = Chosen;
        pipe.FiltersEnabled = true;

        pipe.FiltersEnabled = false;
        Assert.Equal(Chosen, pipe.Filters);                 // tidak di-reset
        pipe.Submit(src, W, H);
        lock (delivered) Assert.Equal(src, delivered[^1]);  // OFF: asli

        pipe.FiltersEnabled = true;
        Assert.Equal(Chosen, pipe.Filters);
        pipe.Submit(src, W, H);
        Assert.True(await WaitFor(() => { lock (delivered) return delivered.Count >= 2; }));
        lock (delivered) Assert.Equal(Expected(src, Chosen), delivered[^1]);   // ON lagi: nilai terakhir
    }

    // ---- 5. Reset nilai tidak mengubah ON/OFF

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mengembalikan_nilai_ke_netral_tidak_mengubah_status_ON_OFF(bool enabled)
    {
        using var pipe = new FramePipeline((_, _, _) => { });
        pipe.Filters = Chosen;
        pipe.FiltersEnabled = enabled;

        pipe.Filters = FilterSettings.Default;              // yang dilakukan Reset Filters

        Assert.Equal(enabled, pipe.FiltersEnabled);
        Assert.True(pipe.Filters.IsDefault);
    }

    // ---- urutan dan konkurensi

    [Fact]
    public async Task Gambar_terproses_yang_lama_tidak_tampil_setelah_gambar_asli_yang_lebih_baru_saat_filter_dimatikan()
    {
        var delivered = new List<byte>();
        using var pipe = new FramePipeline((px, _, _) =>
        {
            if (px[3] != 200) Thread.Sleep(150);            // pengiriman gambar terproses lambat
            lock (delivered) delivered.Add(px[3]);
        });
        pipe.Filters = Chosen;
        pipe.FiltersEnabled = true;
        pipe.Submit(Frame(100), W, H);                      // diproses lalu sedang dikirim (lambat)
        await Task.Delay(40);

        pipe.FiltersEnabled = false;                        // pengguna mematikan Filter
        pipe.Submit(Frame(200), W, H);                      // gambar asli yang lebih baru

        await Task.Delay(400);
        lock (delivered)
        {
            Assert.Equal(200, delivered[^1]);               // yang terbaru selalu terakhir
            Assert.Equal(1, delivered.Count(a => a == 200));
        }
    }

    [Fact]
    public async Task Toggle_cepat_dari_thread_lain_tidak_pernah_membuat_urutan_gambar_mundur()
    {
        const int frames = 240;
        var delivered = new List<byte>();
        using var pipe = new FramePipeline((px, _, _) => { lock (delivered) delivered.Add(px[3]); });
        pipe.Filters = Chosen;

        using var stop = new CancellationTokenSource();
        var toggler = Task.Run(() =>
        {
            var on = false;
            while (!stop.IsCancellationRequested) { pipe.FiltersEnabled = on = !on; Thread.Yield(); }
        });
        var scrubber = Task.Run(() =>
        {
            var v = 0;
            while (!stop.IsCancellationRequested) { pipe.Filters = new FilterSettings { Brightness = (v++ % 20) - 10 }; Thread.Yield(); }
        });

        for (var i = 1; i <= frames; i++)
        {
            pipe.Submit(Frame((byte)i), W, H);              // alpha = nomor gambar; alpha tidak disentuh filter
            if (i % 8 == 0) await Task.Delay(1);
        }
        pipe.FiltersEnabled = false;
        pipe.Submit(Frame(255), W, H);                      // penutup: asli, paling baru
        stop.Cancel();
        await Task.WhenAll(toggler, scrubber);

        Assert.True(await WaitFor(() => { lock (delivered) return delivered.Count > 0 && delivered[^1] == 255; }));
        lock (delivered)
        {
            for (var i = 1; i < delivered.Count; i++)
                Assert.True(delivered[i] >= delivered[i - 1], $"Gambar {delivered[i]} tampil setelah gambar {delivered[i - 1]}.");
        }
    }

    // ---- 6. tidak ada sesi streaming baru

    private static readonly byte[] Video = Convert.FromHexString(
        "000000016742c01fda014016ec0440000003004000000f23c60ca8" + "0000000168ce3c80" + "0000000165" + new string('a', 400));

    [Fact]
    public async Task Toggle_filter_tidak_membuat_sesi_streaming_atau_koneksi_baru()
    {
        await using var device = new FakeDevice { Payload = Video, ChunkSize = 64 };
        var adb = new FakeStreamAdb(device);
        await using var streamer = new CameraStreamer(adb, new FakeServerFile(), new FakeDecoderFactory(), NullLogger<CameraStreamer>.Instance);
        using var pipe = new FramePipeline((_, _, _) => { });
        streamer.FrameReady += pipe.Submit;                 // dirangkai seperti di CameraViewModel
        var statusChanges = 0;
        streamer.StatusChanged += (_, _) => Interlocked.Increment(ref statusChanges);

        await streamer.StartAsync(new CameraStreamRequest("SERIAL123", CameraFacing.Back, StreamResolution.P1080, 30));
        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        var connections = device.Connections;
        var log = adb.Log.ToArray();
        var servers = adb.Servers.Count;
        var changesBefore = Volatile.Read(ref statusChanges);

        for (var i = 0; i < 20; i++) pipe.FiltersEnabled = i % 2 == 0;   // ON, OFF, ON, ... saat sesi berjalan
        await Task.Delay(100);

        Assert.Equal(StreamState.Streaming, streamer.Status.State);
        Assert.Equal(connections, device.Connections);      // tidak ada koneksi soket baru
        Assert.Equal(log, adb.Log.ToArray());               // tidak ada push/forward/server baru di sisi adb
        Assert.Equal(servers, adb.Servers.Count);
        Assert.Equal(1, adb.MaxConcurrentServers);
        Assert.Equal(changesBefore, Volatile.Read(ref statusChanges));   // tidak ada perubahan status (Starting/Switching/dst.)
    }
}
