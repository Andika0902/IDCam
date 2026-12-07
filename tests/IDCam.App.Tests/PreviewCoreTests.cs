using IDCam.App.Preview;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>
/// Urutan Clear / OnFrame / Flush pada PreviewCore, dengan "thread UI" buatan: antrean tindakan yang dijalankan satu per satu oleh tes. Tidak ada WPF dan
/// tidak ada waktu tunggu; urutan eksekusi sepenuhnya ditentukan tes.
/// </summary>
public class PreviewCoreTests
{
    private sealed class Rig
    {
        public List<Action> Queue { get; } = new();
        public List<string> Events { get; } = new();
        public List<byte[]> DrawnBuffers { get; } = new();
        public PreviewCore Core { get; }

        public Rig()
        {
            Core = new PreviewCore(
                action => Queue.Add(action),
                (buffer, w, h) =>
                {
                    Assert.Equal(w * h * 4, buffer.Length);          // ukuran buffer selalu cocok dengan ukuran gambar yang digambar
                    Events.Add($"draw:{buffer[3]}:{w}x{h}");
                    DrawnBuffers.Add(buffer);
                },
                () => Events.Add("clear"));
        }

        public void RunNext() { var a = Queue[0]; Queue.RemoveAt(0); a(); }
        public void RunAt(int index) { var a = Queue[index]; Queue.RemoveAt(index); a(); }
        public void RunAll() { while (Queue.Count > 0) RunNext(); }
    }

    private static byte[] Frame(byte tag, int w = 4, int h = 2)
    {
        var img = new byte[w * h * 4];
        for (var i = 0; i < img.Length; i += 4) img[i + 3] = tag;   // alpha = nomor gambar
        return img;
    }

    // Cacat lama: Flush yang dijadwalkan sebelum Clear masih jalan setelah gambar baru masuk, menggambar gambar baru,
    // lalu Flush baru menukar buffer lagi dan menggambar isi buffer LAMA (gambar basi); Clear di antaranya menghapus gambar baru.
    [Fact]
    public void Clear_lalu_OnFrame_lalu_Flush_lama_lalu_Flush_baru_menggambar_gambar_baru_tepat_sekali_setelah_Clear()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1), 4, 2);                            // Flush#1 (generasi 0) terjadwal
        rig.Core.Clear();                                            // Clear (generasi 1) terjadwal
        rig.Core.OnFrame(Frame(2), 4, 2);                            // Flush#2 (generasi 1) terjadwal
        Assert.Equal(3, rig.Queue.Count);

        rig.RunNext();                                               // Flush lama
        rig.RunNext();                                               // Clear
        rig.RunNext();                                               // Flush baru

        Assert.Equal(new[] { "clear", "draw:2:4x2" }, rig.Events);   // gambar 1 tidak pernah tampil; gambar 2 tampil sekali, sesudah Clear
        Assert.Equal(1, rig.Core.Drawn);
    }

    [Fact]
    public void Flush_lama_tidak_mengubah_status_jadwal_milik_generasi_baru()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1), 4, 2);
        rig.Core.Clear();
        rig.Core.OnFrame(Frame(2), 4, 2);                            // menjadwalkan Flush baru (_scheduled = true)
        rig.RunAt(0);                                                // Flush lama: tidak boleh menurunkan _scheduled milik Flush baru
        rig.Core.OnFrame(Frame(3), 4, 2);                            // harus menumpang Flush baru, bukan menjadwalkan yang ketiga
        Assert.Equal(2, rig.Queue.Count);                            // Clear + Flush baru
        Assert.Equal(1, rig.Core.Skipped);
        rig.RunAll();
        Assert.Equal(new[] { "clear", "draw:3:4x2" }, rig.Events);
    }

    // Walau pelaksana UI menjalankan Flush baru SEBELUM Clear (prioritas berbeda), gambar baru tidak terhapus.
    [Fact]
    public void Clear_yang_terlambat_tidak_menghapus_gambar_yang_sudah_tampil_dari_sesudahnya()
    {
        var rig = new Rig();
        rig.Core.Clear();
        rig.Core.OnFrame(Frame(5), 4, 2);
        Assert.Equal(2, rig.Queue.Count);
        rig.RunAt(1);                                                // Flush baru lebih dulu
        rig.RunAt(0);                                                // Clear terlambat
        Assert.Equal(new[] { "draw:5:4x2" }, rig.Events);
    }

    [Fact]
    public void Clear_tanpa_gambar_baru_menghapus_gambar_lama()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1), 4, 2);
        rig.RunAll();
        rig.Core.Clear();
        rig.RunAll();
        Assert.Equal(new[] { "draw:1:4x2", "clear" }, rig.Events);
    }

    [Fact]
    public void Flush_kedua_tanpa_gambar_baru_tidak_menggambar_ulang_buffer_lama()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1), 4, 2);
        rig.RunAll();
        rig.Core.OnFrame(Frame(2), 4, 2);
        rig.RunAll();
        Assert.Equal(new[] { "draw:1:4x2", "draw:2:4x2" }, rig.Events);
        Assert.Equal(2, rig.Core.Drawn);
    }

    [Fact]
    public void Perubahan_resolusi_sebelum_Flush_menggambar_ukuran_terbaru_dengan_buffer_yang_cocok()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1, 4, 2), 4, 2);
        rig.Core.OnFrame(Frame(2, 8, 4), 8, 4);                      // ukuran berubah sebelum Flush sempat jalan
        rig.RunAll();
        rig.Core.OnFrame(Frame(3, 2, 2), 2, 2);                      // mengecil lagi
        rig.RunAll();
        rig.Core.OnFrame(Frame(4, 8, 4), 8, 4);
        rig.RunAll();
        Assert.Equal(new[] { "draw:2:8x4", "draw:3:2x2", "draw:4:8x4" }, rig.Events);   // Assert.Equal(w*h*4, buffer.Length) di rig ikut diperiksa
    }

    [Fact]
    public void Gambar_dengan_panjang_tidak_cocok_atau_ukuran_nol_ditolak_tanpa_menjadwalkan()
    {
        var rig = new Rig();
        rig.Core.OnFrame(new byte[10], 4, 2);
        rig.Core.OnFrame(Frame(1), 0, 2);
        rig.Core.OnFrame(Frame(1), 4, -1);
        Assert.Empty(rig.Queue);
    }

    // Buffer yang sedang digambar (_render) tidak pernah ditulis OnFrame (hanya _pending).
    [Fact]
    public void OnFrame_berikutnya_tidak_mengubah_buffer_yang_baru_digambar()
    {
        var rig = new Rig();
        rig.Core.OnFrame(Frame(1), 4, 2);
        rig.RunAll();
        var drawn = rig.DrawnBuffers[0];
        var copy = drawn.ToArray();
        rig.Core.OnFrame(Frame(9), 4, 2);                            // menulis ke buffer pending, bukan ke buffer yang digambar
        Assert.Equal(copy, drawn);
        rig.RunAll();
        Assert.NotSame(drawn, rig.DrawnBuffers[1]);                  // dua buffer bergantian
    }

    [Fact]
    public async Task Producer_bersamaan_dengan_Clear_dan_Flush_tidak_pernah_menggambar_ukuran_atau_buffer_yang_rusak()
    {
        var ui = new object();
        var events = 0;
        var queue = new Queue<Action>();
        var core = new PreviewCore(a => { lock (ui) queue.Enqueue(a); }, (buffer, w, h) => { Assert.Equal(w * h * 4, buffer.Length); Interlocked.Increment(ref events); }, () => { });
        var done = false;
        var producer = Task.Run(() => { for (var i = 0; i < 20000; i++) { var s = (i % 3) + 1; core.OnFrame(Frame(1, 2 * s, 2), 2 * s, 2); if (i % 50 == 0) core.Clear(); } Volatile.Write(ref done, true); });
        while (!Volatile.Read(ref done) || queue.Count > 0)
        {
            Action? next = null;
            lock (ui) { if (queue.Count > 0) next = queue.Dequeue(); }
            next?.Invoke();
        }
        await producer;
        Assert.True(Volatile.Read(ref events) > 0);
    }
}
