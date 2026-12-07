using IDCam.Core.Settings;
using IDCam.Streaming.Diagnostics;
using IDCam.Streaming.Processing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

/// <summary>
/// Perilaku FramePipeline di bawah beban dan saat siklus hidup berubah: antrean terbatas, gambar lama dibuang, tidak ada gambar basi setelah Reset,
/// Filter OFF melewati seluruh pemrosesan, dan disposal aman. Memakai FramePipeline asli (bukan mock) dengan penerima gambar buatan tes.
/// </summary>
public class FramePipelineRobustnessTests
{
    private const int W = 8, H = 6;
    private static readonly FilterSettings Heavy = new() { Brightness = 40, Contrast = 130, Saturation = 150, Temperature = 25, Sharpness = 30, Gamma = 1.3 };

    private static byte[] Frame(byte tag)
    {
        var img = new byte[W * H * 4];
        for (var i = 0; i < img.Length; i += 4) { img[i] = 10; img[i + 1] = 100; img[i + 2] = 200; img[i + 3] = tag; }   // alpha = nomor gambar
        return img;
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int ms = 3000)
    {
        var until = Environment.TickCount64 + ms;
        while (!condition() && Environment.TickCount64 < until) await Task.Delay(5);
        return condition();
    }

    [Fact]
    public void Frame_dengan_dimensi_atau_panjang_buffer_tidak_valid_ditolak()
    {
        var delivered = 0;
        using var pipeline = new FramePipeline((_, _, _) => Interlocked.Increment(ref delivered));
        pipeline.Submit(Frame(1), 0, H);
        pipeline.Submit(new byte[W * H * 4 - 4], W, H); // buffer kurang 4 byte
        pipeline.Submit(Frame(3), -1, H);
        Assert.Equal(0, delivered);
        Assert.Equal(3, pipeline.Dropped);
    }

    [Fact]
    public async Task Antrean_terbatas_gambar_lama_dibuang_saat_penerima_lambat()
    {
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var tags = new List<byte>();
        using var pipeline = new FramePipeline((bgra, _, _) =>
        {
            lock (tags) tags.Add(bgra[3]);
            entered.Set();
            release.Wait(5000);
        });
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;

        pipeline.Submit(Frame(1), W, H);
        Assert.True(entered.Wait(3000));               // gambar 1 tertahan di penerima
        for (byte t = 2; t <= 200; t++) pipeline.Submit(Frame(t), W, H);   // 199 gambar masuk saat worker macet

        Assert.True(pipeline.Metrics.FramesDropped >= 197, "hampir semua gambar menengah harus digantikan, bukan diantre");
        release.Set();
        Assert.True(await WaitFor(() => { lock (tags) return tags.Count >= 2; }));
        await Task.Delay(100);
        lock (tags)
        {
            Assert.Equal(2, tags.Count);                // 1, lalu hanya gambar TERBARU
            Assert.Equal(200, tags[1]);
        }
    }

    [Fact]
    public async Task Reset_membuang_gambar_menunggu_dan_gambar_lama_tidak_pernah_tampil()
    {
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var tags = new List<byte>();
        using var pipeline = new FramePipeline((bgra, _, _) =>
        {
            lock (tags) tags.Add(bgra[3]);
            entered.Set();
            release.Wait(5000);
        });
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;

        pipeline.Submit(Frame(1), W, H);
        Assert.True(entered.Wait(3000));
        pipeline.Submit(Frame(2), W, H);                // menunggu di slot

        var reset = Task.Run(pipeline.Reset);           // menunggu penyerahan gambar 1 yang sedang berjalan selesai
        await Task.Delay(50);
        Assert.False(reset.IsCompleted, "Reset harus menunggu penyerahan yang sedang berlangsung (penghalang)");
        release.Set();
        await reset.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(100);
        lock (tags) Assert.Equal(new byte[] { 1 }, tags.ToArray());    // gambar 2 (sesi lama) tidak pernah tampil

        // Setelah Reset pipeline tetap hidup dan gambar baru tampil.
        pipeline.Submit(Frame(3), W, H);
        Assert.True(await WaitFor(() => { lock (tags) return tags.Contains(3); }));
    }

    [Fact]
    public async Task Reset_tidak_mengubah_pengaturan_filter_zoom_atau_saklar()
    {
        using var pipeline = new FramePipeline((_, _, _) => { });
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;
        pipeline.DigitalZoom = 2.0;
        pipeline.Reset();
        await Task.Yield();
        Assert.Equal(Heavy, pipeline.Filters);
        Assert.True(pipeline.FiltersEnabled);
        Assert.Equal(2.0, pipeline.DigitalZoom);
    }

    [Fact]
    public async Task Filter_OFF_melewatkan_seluruh_pemrosesan_walau_nilai_berat_tersimpan()
    {
        var received = new List<byte[]>();
        using var pipeline = new FramePipeline((bgra, _, _) => { lock (received) received.Add(bgra.ToArray()); });
        pipeline.Filters = Heavy;                         // nilai tersimpan, saklar OFF (default)
        var src = Frame(7);

        for (var i = 0; i < 20; i++) pipeline.Submit(src, W, H);

        Assert.False(pipeline.FiltersEnabled);
        Assert.Equal(0, pipeline.Processed);              // worker tidak menyentuh satu gambar pun
        Assert.True(pipeline.IsIdentity);
        lock (received) { Assert.Equal(20, received.Count); Assert.All(received, r => Assert.Equal(src, r)); }

        pipeline.FiltersEnabled = true;                   // ON: nilai sebelumnya langsung dipakai tanpa restart
        pipeline.Submit(src, W, H);
        Assert.True(await WaitFor(() => pipeline.Processed >= 1));
        Assert.Equal(Heavy, pipeline.Filters);

        pipeline.FiltersEnabled = false;                  // OFF lagi: nilai tidak berubah
        Assert.Equal(Heavy, pipeline.Filters);
        Assert.True(pipeline.IsIdentity);
    }

    [Fact]
    public async Task Zoom_digital_tetap_bekerja_saat_Filter_OFF_tetapi_filter_warna_tidak()
    {
        var received = new List<byte[]>();
        using var pipeline = new FramePipeline((bgra, _, _) => { lock (received) received.Add(bgra.ToArray()); });
        pipeline.Filters = Heavy;
        pipeline.DigitalZoom = 2.0;
        pipeline.Submit(Frame(9), W, H);
        Assert.True(await WaitFor(() => { lock (received) return received.Count == 1; }));
        // Gambar seragam: zoom tidak mengubah warna; bila filter ikut jalan warnanya pasti berubah dari (10,100,200).
        lock (received) Assert.Equal(new byte[] { 10, 100, 200, 9 }, received[0].Take(4).ToArray());
    }

    [Fact]
    public async Task Dispose_menghentikan_worker_dan_tidak_ada_keluaran_sesudahnya()
    {
        var count = 0;
        var pipeline = new FramePipeline((_, _, _) => Interlocked.Increment(ref count));
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;
        pipeline.Submit(Frame(1), W, H);
        await WaitFor(() => Volatile.Read(ref count) >= 1);

        pipeline.Dispose();
        Assert.False(pipeline.IsWorkerAlive);
        var after = Volatile.Read(ref count);
        pipeline.Submit(Frame(2), W, H);
        pipeline.FiltersEnabled = false;
        pipeline.Submit(Frame(3), W, H);                  // jalur langsung pun tidak boleh menyerahkan setelah Dispose
        await Task.Delay(100);
        Assert.Equal(after, Volatile.Read(ref count));
        pipeline.Dispose();                               // aman dipanggil dua kali
    }

    [Fact]
    public async Task Toggle_submit_reset_dan_dispose_bersamaan_tidak_melempar_dan_tidak_menyerahkan_setelah_Dispose()
    {
        var count = 0;
        var errors = new List<Exception>();
        var pipeline = new FramePipeline((_, _, _) => Interlocked.Increment(ref count));
        pipeline.Filters = Heavy;
        using var stop = new CancellationTokenSource();
        Task Loop(Action body) => Task.Run(() =>
        {
            try { while (!stop.IsCancellationRequested) body(); }
            catch (Exception ex) { lock (errors) errors.Add(ex); }
        });

        var frame = Frame(5);
        var tasks = new[]
        {
            Loop(() => pipeline.Submit(frame, W, H)),
            Loop(() => pipeline.FiltersEnabled = !pipeline.FiltersEnabled),
            Loop(() => pipeline.Filters = Heavy with { Brightness = Environment.TickCount % 50 }),
            Loop(pipeline.Reset),
        };
        await Task.Delay(300);
        pipeline.Dispose();
        var atDispose = Volatile.Read(ref count);
        await Task.Delay(150);
        stop.Cancel();
        await Task.WhenAll(tasks);

        Assert.Empty(errors);
        Assert.Equal(atDispose, Volatile.Read(ref count));
        Assert.False(pipeline.IsWorkerAlive);
    }

    [Fact]
    public void Metrik_agregat_menghitung_dibuang_dan_jendela_laporan_direset()
    {
        var m = new StreamMetrics();
        for (var i = 0; i < 10; i++) m.OnFrameDecoded();
        m.OnFrameDropped();
        m.OnFrameProcessed(0, 100);
        m.OnDecoderWrite(50);
        var report = m.TakeReport();
        Assert.Equal(10, report.FramesDecoded);
        Assert.Equal(1, report.FramesDropped);
        Assert.Equal(1, report.FramesProcessed);
        Assert.True(report.BacklogSuspected(30));   // 1 dari 10 dibuang = 10%, di atas ambang 5%
        var next = m.TakeReport();
        Assert.Equal(0, next.FramesDecoded);
        Assert.Equal(0, next.FramesDropped);
    }

    [Fact]
    public async Task Laporan_berkala_hanya_keluar_setelah_interval_dan_tidak_per_frame()
    {
        var m = new StreamMetrics();
        m.OnFrameDecoded();
        Assert.False(m.TakeReportIfDue(TimeSpan.FromSeconds(30), out _));
        await Task.Delay(60);
        Assert.True(m.TakeReportIfDue(TimeSpan.FromMilliseconds(40), out var report));
        Assert.Equal(1, report.FramesDecoded);
        Assert.False(m.TakeReportIfDue(TimeSpan.FromMilliseconds(40), out _));   // jendela baru baru saja dimulai
    }
}
