using IDCam.Core.Settings;
using IDCam.Streaming.Processing;
using Xunit;

namespace IDCam.Streaming.Tests;

/// <summary>
/// Tes regresi race pada FramePipeline. Urutan dipaksa dengan <c>BeforeDeliverHook</c> (titik tahan satu kali) dan ManualResetEventSlim, tanpa Task.Delay sebagai
/// sinkronisasi. Setiap tes menyebut cacat yang diburu pada implementasi lama.
/// </summary>
public class FramePipelineRaceTests
{
    private const int W = 8, H = 6;
    private static readonly FilterSettings Heavy = new() { Brightness = 40, Contrast = 130, Saturation = 150, Temperature = 25, Sharpness = 30, Gamma = 1.3 };

    private static byte[] Frame(byte tag)
    {
        var img = new byte[W * H * 4];
        for (var i = 0; i < img.Length; i += 4) { img[i] = 10; img[i + 1] = 100; img[i + 2] = 200; img[i + 3] = tag; }
        return img;
    }

    /// <summary>Menahan pemanggilan hook PERTAMA sampai <see cref="Release"/>; pemanggilan berikutnya lewat.</summary>
    private sealed class OneShotGate
    {
        private int _used;
        public ManualResetEventSlim Reached { get; } = new();
        public ManualResetEventSlim Released { get; } = new();
        public void Hook() { if (Interlocked.Exchange(ref _used, 1) == 0) { Reached.Set(); Released.Wait(5000); } }
        public void Release() => Released.Set();
    }

    private sealed class Sink
    {
        private readonly List<byte> _tags = new();
        private readonly Dictionary<byte, ManualResetEventSlim> _waiters = new();
        public void Receive(ReadOnlySpan<byte> bgra, int w, int h)
        {
            var tag = bgra[3];
            lock (_tags) { _tags.Add(tag); if (_waiters.TryGetValue(tag, out var e)) e.Set(); }
        }
        public byte[] Tags { get { lock (_tags) return _tags.ToArray(); } }
        public ManualResetEventSlim WaitersFor(byte tag) { lock (_tags) { if (!_waiters.TryGetValue(tag, out var e)) { _waiters[tag] = e = new ManualResetEventSlim(_tags.Contains(tag)); } return e; } }
    }

    // Cacat lama: jalur langsung tidak punya generasi. Submit yang sudah lolos pemeriksaan awal lalu menunggu _deliver akan menyerahkan gambar
    // sesi lama SESUDAH Reset kembali.
    [Fact]
    public async Task Jalur_langsung_gambar_dari_sebelum_Reset_tidak_diserahkan_sesudah_Reset_kembali()
    {
        var sink = new Sink();
        var gate = new OneShotGate();
        using var pipeline = new FramePipeline(sink.Receive) { BeforeDeliverHook = gate.Hook };

        var old = Task.Run(() => pipeline.Submit(Frame(1), W, H));   // jalur langsung (filter OFF); tertahan tepat sebelum menyerahkan
        Assert.True(gate.Reached.Wait(5000));
        pipeline.Reset();                                            // sesi lama berakhir
        gate.Release();
        await old.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(sink.Tags);                                     // gambar sesi lama dibuang
        pipeline.Submit(Frame(2), W, H);
        Assert.Equal(new byte[] { 2 }, sink.Tags);                   // gambar sesi baru tetap tampil
    }

    // Jalur pemrosesan: gambar sudah diambil worker dan selesai diproses ketika Reset terjadi.
    [Fact]
    public void Jalur_pemrosesan_gambar_yang_sedang_diproses_saat_Reset_tidak_diserahkan()
    {
        var sink = new Sink();
        var gate = new OneShotGate();
        using var pipeline = new FramePipeline(sink.Receive) { BeforeDeliverHook = gate.Hook };
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;

        pipeline.Submit(Frame(1), W, H);
        Assert.True(gate.Reached.Wait(5000));                        // worker menahan hasil gambar 1 sebelum penyerahan
        pipeline.Reset();
        gate.Release();
        pipeline.Submit(Frame(2), W, H);

        Assert.True(sink.WaitersFor(2).Wait(5000));
        Assert.Equal(new byte[] { 2 }, sink.Tags);                   // worker serial: saat 2 tampil, nasib 1 sudah diputuskan (dibuang)
    }

    // Kedua jalur memakai aturan generasi yang sama: gambar yang masuk SESUDAH Reset tidak ikut terbuang.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gambar_sesudah_Reset_tampil_di_kedua_jalur(bool withFilter)
    {
        var sink = new Sink();
        using var pipeline = new FramePipeline(sink.Receive);
        if (withFilter) { pipeline.Filters = Heavy; pipeline.FiltersEnabled = true; }
        pipeline.Reset();
        pipeline.Submit(Frame(7), W, H);
        Assert.True(sink.WaitersFor(7).Wait(5000));
        Assert.Equal(new byte[] { 7 }, sink.Tags);
    }

    // Reset tidak boleh membuang gambar generasi baru yang sudah ada di slot (hanya generasi lama).
    [Fact]
    public void Reset_tidak_membuang_gambar_generasi_baru_di_slot()
    {
        var sink = new Sink();
        var gate = new OneShotGate();
        using var pipeline = new FramePipeline(sink.Receive) { BeforeDeliverHook = gate.Hook };
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;

        pipeline.Submit(Frame(1), W, H);
        Assert.True(gate.Reached.Wait(5000));
        pipeline.Reset();
        pipeline.Submit(Frame(2), W, H);                             // generasi baru, menunggu di slot saat worker masih menahan gambar 1
        gate.Release();
        Assert.True(sink.WaitersFor(2).Wait(5000));
        Assert.Equal(new byte[] { 2 }, sink.Tags);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reset_dari_dalam_keluaran_tidak_menemui_jalan_buntu(bool withFilter)
    {
        FramePipeline? pipeline = null;
        using var done = new ManualResetEventSlim();
        pipeline = new FramePipeline((_, _, _) => { pipeline!.Reset(); done.Set(); });
        using var owned = pipeline;
        if (withFilter) { pipeline.Filters = Heavy; pipeline.FiltersEnabled = true; }

        var submit = Task.Run(() => pipeline.Submit(Frame(1), W, H));
        Assert.True(done.Wait(5000), "Reset dari dalam keluaran harus selesai (Monitor dapat dimasuki ulang)");
        Assert.True(SpinWait.SpinUntil(() => submit.IsCompleted, 5000));
    }

    // Cacat lama: hasil Join diabaikan dan tidak ada tanda bahwa keluaran masih tersangkut.
    [Fact]
    public void Dispose_melaporkan_shutdown_tidak_bersih_bila_keluaran_tersangkut_dan_tidak_ada_keluaran_sesudahnya()
    {
        var sink = new Sink();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var pipeline = new FramePipeline((bgra, w, h) => { sink.Receive(bgra, w, h); entered.Set(); release.Wait(5000); }, null, TimeSpan.FromMilliseconds(100));
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;

        pipeline.Submit(Frame(1), W, H);
        Assert.True(entered.Wait(5000));
        pipeline.Submit(Frame(2), W, H);                             // menunggu di slot
        pipeline.Dispose();                                          // keluaran tersangkut: kehabisan waktu, bukan menggantung
        Assert.False(pipeline.ShutdownWasClean);

        release.Set();
        SpinWait.SpinUntil(() => !pipeline.IsWorkerAlive, 5000);
        Assert.False(pipeline.IsWorkerAlive);
        Assert.Equal(new byte[] { 1 }, sink.Tags);                   // gambar 2 tidak pernah diserahkan setelah Dispose
    }

    [Fact]
    public void Dispose_normal_melaporkan_shutdown_bersih_dan_aman_dua_kali()
    {
        var pipeline = new FramePipeline((_, _, _) => { });
        pipeline.Dispose();
        Assert.True(pipeline.ShutdownWasClean);
        pipeline.Dispose();
        Assert.True(pipeline.ShutdownWasClean);
    }

    // Dispose dari dalam keluaran (thread worker sendiri) tidak boleh menunggu dirinya sendiri.
    [Fact]
    public void Dispose_dari_dalam_keluaran_tidak_menggantung()
    {
        FramePipeline? pipeline = null;
        using var done = new ManualResetEventSlim();
        pipeline = new FramePipeline((_, _, _) => { pipeline!.Dispose(); done.Set(); }, null, TimeSpan.FromSeconds(30));
        pipeline.Filters = Heavy;
        pipeline.FiltersEnabled = true;
        pipeline.Submit(Frame(1), W, H);
        Assert.True(done.Wait(5000));
    }
}
