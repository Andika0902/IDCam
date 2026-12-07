using IDCam.Core.Settings;
using IDCam.Streaming.Processing;
using Xunit;

namespace IDCam.Streaming.Tests;

public class FrameProcessorTests
{
    private const int W = 16, H = 12;

    private static byte[] Gradient()
    {
        var img = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                img[i] = (byte)(x * 255 / (W - 1));          // B
                img[i + 1] = (byte)(y * 255 / (H - 1));      // G
                img[i + 2] = (byte)((x + y) * 255 / (W + H - 2)); // R
                img[i + 3] = 255;
            }
        return img;
    }

    private static byte[] Solid(byte b, byte g, byte r)
    {
        var img = new byte[W * H * 4];
        for (var i = 0; i < img.Length; i += 4) { img[i] = b; img[i + 1] = g; img[i + 2] = r; img[i + 3] = 255; }
        return img;
    }

    private static byte[] Run(byte[] src, FilterSettings f, double zoom = 1.0)
    {
        var dst = new byte[src.Length];
        new FrameProcessor().Process(src, W, H, f, zoom, dst);
        return dst;
    }

    private static double Mean(byte[] img, int channel)
    {
        double sum = 0;
        for (var i = channel; i < img.Length; i += 4) sum += img[i];
        return sum / (img.Length / 4);
    }

    // ---- default / identitas / sumber

    [Fact]
    public void Default_menghasilkan_gambar_asli_persis_dan_dikenali_sebagai_identitas()
    {
        var src = Gradient();
        Assert.True(FrameProcessor.IsIdentity(FilterSettings.Default, 1.0));
        Assert.Equal(src, Run(src, FilterSettings.Default));
    }

    [Fact]
    public void Gambar_sumber_tidak_pernah_diubah()
    {
        var src = Gradient();
        var copy = (byte[])src.Clone();
        Run(src, new FilterSettings { Brightness = 40, Contrast = 150, Saturation = 20, Temperature = 60, Sharpness = 100, Gamma = 1.7 }, 2.0);
        Assert.Equal(copy, src);
    }

    [Fact]
    public void Semua_filter_aktif_bersamaan_menghasilkan_gambar_valid_berbeda_dari_asli_dengan_alpha_utuh()
    {
        var src = Gradient();
        var f = new FilterSettings { Brightness = 20, Contrast = 130, Saturation = 150, Temperature = 30, Sharpness = 50, Gamma = 1.2 };
        var dst = Run(src, f, 1.5);
        Assert.NotEqual(src, dst);
        for (var i = 3; i < dst.Length; i += 4) Assert.Equal(255, dst[i]);
    }

    [Fact]
    public void Buffer_salah_ukuran_atau_sama_ditolak()
    {
        var p = new FrameProcessor();
        var src = Gradient();
        Assert.Throws<ArgumentException>(() => p.Process(src, W, H, FilterSettings.Default, 1.0, new byte[10]));
        Assert.Throws<ArgumentException>(() => p.Process(src, W, H, FilterSettings.Default, 1.0, src));
    }

    // ---- masing-masing filter

    [Fact]
    public void Brightness_positif_menaikkan_dan_negatif_menurunkan_dengan_jepit_0_255()
    {
        var src = Solid(100, 100, 100);
        Assert.True(Mean(Run(src, new FilterSettings { Brightness = 40 }), 1) > 100);
        Assert.True(Mean(Run(src, new FilterSettings { Brightness = -40 }), 1) < 100);
        Assert.All(Run(Solid(200, 200, 200), new FilterSettings { Brightness = 100 }).Where((_, i) => i % 4 != 3), v => Assert.Equal(255, v));
        Assert.All(Run(Solid(50, 50, 50), new FilterSettings { Brightness = -100 }).Where((_, i) => i % 4 != 3), v => Assert.Equal(0, v));
    }

    [Fact]
    public void Contrast_nol_meratakan_ke_abu_tengah_dan_200_memperlebar_selisih()
    {
        var src = Gradient();
        var flat = Run(src, new FilterSettings { Contrast = 0 });
        Assert.All(flat.Where((_, i) => i % 4 != 3), v => Assert.InRange(v, 127, 128));

        var dark = Solid(64, 64, 64); var light = Solid(192, 192, 192);
        Assert.True(Run(dark, new FilterSettings { Contrast = 200 })[0] < 64);
        Assert.True(Run(light, new FilterSettings { Contrast = 200 })[0] > 192);
        Assert.True(Run(dark, new FilterSettings { Contrast = 50 })[0] > 64);
    }

    [Fact]
    public void Saturation_nol_menjadi_abu_abu_dan_200_menambah_warna()
    {
        var src = Solid(40, 80, 200);   // B,G,R
        var gray = Run(src, new FilterSettings { Saturation = 0 });
        for (var i = 0; i < gray.Length; i += 4)
        {
            Assert.InRange(Math.Abs(gray[i] - gray[i + 1]), 0, 1);
            Assert.InRange(Math.Abs(gray[i + 1] - gray[i + 2]), 0, 1);
        }
        var more = Run(src, new FilterSettings { Saturation = 200 });
        Assert.True(more[2] - more[0] > src[2] - src[0]);   // selisih R-B membesar
        var less = Run(src, new FilterSettings { Saturation = 50 });
        Assert.True(less[2] - less[0] < src[2] - src[0]);
    }

    [Fact]
    public void Temperature_positif_menghangatkan_negatif_mendinginkan_dan_hijau_tetap()
    {
        var src = Solid(120, 120, 120);
        var warm = Run(src, new FilterSettings { Temperature = 100 });
        Assert.True(warm[2] > 120); Assert.True(warm[0] < 120); Assert.Equal(120, warm[1]);
        var cool = Run(src, new FilterSettings { Temperature = -100 });
        Assert.True(cool[2] < 120); Assert.True(cool[0] > 120); Assert.Equal(120, cool[1]);
    }

    [Fact]
    public void Gamma_di_atas_1_mencerahkan_tengah_dan_di_bawah_1_menggelapkan_tanpa_menggeser_hitam_putih()
    {
        var mid = Solid(128, 128, 128);
        Assert.True(Run(mid, new FilterSettings { Gamma = 2.0 })[0] > 128);
        Assert.True(Run(mid, new FilterSettings { Gamma = 0.5 })[0] < 128);
        Assert.Equal(0, Run(Solid(0, 0, 0), new FilterSettings { Gamma = 2.0 })[0]);
        Assert.Equal(255, Run(Solid(255, 255, 255), new FilterSettings { Gamma = 0.5 })[0]);
    }

    [Fact]
    public void Sharpness_tidak_mengubah_area_rata_tetapi_menajamkan_tepi()
    {
        var flat = Solid(90, 90, 90);
        Assert.Equal(flat, Run(flat, new FilterSettings { Sharpness = 100 }));

        var edge = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var v = (byte)(x < W / 2 ? 80 : 160);
                var i = (y * W + x) * 4; edge[i] = v; edge[i + 1] = v; edge[i + 2] = v; edge[i + 3] = 255;
            }
        var sharp = Run(edge, new FilterSettings { Sharpness = 100 });
        var row = 5 * W * 4;
        Assert.True(sharp[row + (W / 2 - 1) * 4] < 80);    // sisi gelap tepi makin gelap
        Assert.True(sharp[row + (W / 2) * 4] > 160);       // sisi terang makin terang
        Assert.Equal(80, sharp[row]);                       // jauh dari tepi tetap
    }

    // ---- zoom digital

    [Fact]
    public void Zoom_digital_memotong_tengah_dan_menskalakan_ke_ukuran_yang_sama()
    {
        var src = Gradient();
        var z = Run(src, FilterSettings.Default, 2.0);
        Assert.Equal(src.Length, z.Length);
        // Piksel tengah tetap di tengah; sudut keluaran berasal dari sekitar 1/4 gambar sumber, bukan sudut sumber.
        var cx = (H / 2) * W * 4 + (W / 2) * 4;
        Assert.InRange(Math.Abs(z[cx] - src[cx]), 0, 20);
        Assert.True(z[0] > src[0] + 40);                        // B di kiri atas keluaran > B di kiri atas sumber (x ~ W/4)
        Assert.True(Mean(z, 0) > 0 && z.Length == src.Length);
    }

    [Fact]
    public void Zoom_1_0_tanpa_filter_tidak_mengubah_apa_pun_dan_zoom_di_atas_1_mengubahnya()
    {
        var src = Gradient();
        Assert.Equal(src, Run(src, FilterSettings.Default, 1.0));
        Assert.NotEqual(src, Run(src, FilterSettings.Default, 1.5));
    }

    [Fact]
    public void Zoom_pada_gambar_rata_tetap_rata_tanpa_artefak_tepi()
    {
        var flat = Solid(77, 88, 99);
        Assert.Equal(flat, Run(flat, FilterSettings.Default, 3.7));
    }

    [Fact]
    public void Zoom_dan_filter_bisa_dipakai_bersamaan_dan_reset_mengembalikan_asli()
    {
        var src = Gradient();
        var both = Run(src, new FilterSettings { Brightness = 30 }, 2.0);
        Assert.NotEqual(Run(src, FilterSettings.Default, 2.0), both);
        Assert.Equal(src, Run(src, FilterSettings.Default, 1.0));
    }
}

public class FramePipelineTests
{
    private static byte[] Frame(byte v, int w = 8, int h = 6)
    {
        var img = new byte[w * h * 4];
        for (var i = 0; i < img.Length; i += 4) { img[i] = v; img[i + 1] = v; img[i + 2] = v; img[i + 3] = 255; }
        return img;
    }

    private static async Task<bool> WaitFor(Func<bool> cond, int ms = 3000)
    {
        var until = Environment.TickCount64 + ms;
        while (!cond() && Environment.TickCount64 < until) await Task.Delay(5);
        return cond();
    }

    [Fact]
    public void Tanpa_filter_dan_zoom_gambar_diteruskan_langsung_di_thread_yang_sama_tanpa_diubah()
    {
        byte[]? got = null; int? thread = null;
        using var pipe = new FramePipeline((px, w, h) => { got = px.ToArray(); thread = Environment.CurrentManagedThreadId; });
        Assert.True(pipe.IsIdentity);
        var src = Frame(77);
        pipe.Submit(src, 8, 6);
        Assert.Equal(src, got);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Equal(0, pipe.Processed);
    }

    [Fact]
    public async Task Dengan_filter_gambar_diproses_di_thread_lain_dan_reset_kembali_ke_asli()
    {
        var results = new List<byte>(); var threads = new List<int>();
        using var pipe = new FramePipeline((px, w, h) => { lock (results) { results.Add(px[0]); threads.Add(Environment.CurrentManagedThreadId); } });
        pipe.Filters = new FilterSettings { Brightness = 50 };
        Assert.True(pipe.IsIdentity);               // saklar utama Filter masih OFF (default): nilai tersimpan, belum diterapkan
        pipe.FiltersEnabled = true;
        Assert.False(pipe.IsIdentity);
        pipe.Submit(Frame(100), 8, 6);
        Assert.True(await WaitFor(() => { lock (results) return results.Count == 1; }));
        Assert.True(results[0] > 100);
        Assert.NotEqual(Environment.CurrentManagedThreadId, threads[0]);

        pipe.Filters = FilterSettings.Default;     // Reset Filters
        Assert.True(pipe.IsIdentity);
        pipe.Submit(Frame(100), 8, 6);
        lock (results) Assert.Equal(100, results[^1]);
    }

    [Fact]
    public async Task Gambar_terbaru_diprioritaskan_tidak_ada_antrean_saat_pemrosesan_lambat()
    {
        var delivered = new List<byte>(); var gate = new ManualResetEventSlim(false);
        using var pipe = new FramePipeline((px, w, h) => { gate.Wait(2000); lock (delivered) delivered.Add(px[0]); });
        pipe.Filters = new FilterSettings { Gamma = 1.0, Brightness = 1 };
        pipe.FiltersEnabled = true;
        for (byte v = 10; v < 60; v += 1) { pipe.Submit(Frame(v), 8, 6); }   // 50 gambar sementara keluaran tertahan
        gate.Set();
        // Gambar terakhir (v=59, +1 brightness) harus akhirnya sampai; menunggu kondisi, bukan waktu tetap.
        Assert.True(await WaitFor(() => { lock (delivered) return delivered.Count > 0 && delivered[^1] >= 59; }));
        lock (delivered) Assert.True(delivered.Count < 50);    // tidak semua gambar diproses: yang usang dilewati, tidak diantre
        Assert.True(pipe.Dropped > 0);
    }

    [Fact]
    public async Task Gambar_lama_tidak_pernah_tampil_setelah_gambar_langsung_yang_lebih_baru()
    {
        var delivered = new List<byte>();
        using var pipe = new FramePipeline((px, w, h) =>
        {
            if (px[0] != 200) Thread.Sleep(150);                 // keluaran gambar terproses lambat
            lock (delivered) delivered.Add(px[0]);
        });
        pipe.Filters = new FilterSettings { Brightness = 30 };
        pipe.FiltersEnabled = true;
        pipe.Submit(Frame(100), 8, 6);                           // sedang dikirim ke keluaran (lambat)
        await Task.Delay(40);
        pipe.Filters = FilterSettings.Default;
        pipe.Submit(Frame(200), 8, 6);                           // langsung, lebih baru; menunggu pengiriman sebelumnya selesai
        await Task.Delay(300);
        lock (delivered)
        {
            Assert.Equal(200, delivered[^1]);                    // yang terbaru selalu terakhir
            Assert.Equal(1, delivered.Count(b => b == 200));
        }
    }

    [Fact]
    public void Nilai_di_luar_rentang_dijepit_saat_diatur()
    {
        using var pipe = new FramePipeline((_, _, _) => { });
        pipe.Filters = new FilterSettings { Brightness = 999, Gamma = double.NaN };
        Assert.True(pipe.Filters.IsValid);
        pipe.DigitalZoom = 50; Assert.Equal(4.0, pipe.DigitalZoom);
        pipe.DigitalZoom = 0.1; Assert.Equal(1.0, pipe.DigitalZoom);
    }

    [Fact]
    public async Task Ukuran_frame_berubah_dan_dispose_tidak_menyebabkan_masalah()
    {
        var sizes = new List<(int, int)>();
        var pipe = new FramePipeline((px, w, h) => { lock (sizes) sizes.Add((w, h)); });
        pipe.DigitalZoom = 2.0;
        pipe.Submit(Frame(50, 8, 6), 8, 6);
        Assert.True(await WaitFor(() => { lock (sizes) return sizes.Count >= 1; }));
        await Task.Delay(30);
        pipe.Submit(Frame(50, 16, 12), 16, 12);
        Assert.True(await WaitFor(() => { lock (sizes) return sizes.Contains((16, 12)); }));
        pipe.Dispose();
        pipe.Dispose();
        pipe.Submit(Frame(1), 8, 6);   // setelah dispose: diabaikan, tidak melempar
    }
}
