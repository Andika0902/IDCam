using System.Runtime.InteropServices;
using IDCam.Core.Settings;

namespace IDCam.Streaming.Processing;

/// <summary>
/// Memproses satu gambar BGRA (4 byte per piksel, tanpa padding): zoom digital (crop tengah + skala bilinear ke ukuran yang sama),
/// penyesuaian warna lewat LUT per kanal, saturasi, lalu sharpness (unsharp mask 3x3). Tahap yang netral dilewati; bila semua netral
/// tidak ada yang dihitung (<see cref="IsIdentity"/>). Buffer perantara dipakai ulang, baris diproses paralel. Satu instance = satu thread pemanggil.
///
/// Urutan per kanal: temperatur (gain R naik, B turun) -> brightness (±100 = ±0,5 skala penuh) -> kontras (di sekitar 0,5) -> gamma (x^(1/gamma)).
/// Saturasi memakai luma BT.601. Sharpness: out = c + 1,5 * (p/100) * (c - rata-rata 3x3).
/// </summary>
public sealed class FrameProcessor
{
    private const double ZoomEpsilon = 1e-9;

    private byte[] _tmpA = Array.Empty<byte>();
    private byte[] _tmpB = Array.Empty<byte>();
    private int[] _xi = Array.Empty<int>(), _xw = Array.Empty<int>(), _yi = Array.Empty<int>(), _yw = Array.Empty<int>();
    private int[] _xo0 = Array.Empty<int>(), _xo1 = Array.Empty<int>();
    private readonly byte[] _lutB = new byte[256], _lutG = new byte[256], _lutR = new byte[256];
    private FilterSettings? _lutFor;

    static FrameProcessor()
    {
        // ApplyColor membaca piksel BGRA sebagai uint; urutan byte itu bergantung pada little-endian (semua target Windows x64/ARM64).
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("FrameProcessor membutuhkan platform little-endian.");
    }

    public static bool IsIdentity(FilterSettings filters, double zoom) => filters.IsDefault && zoom <= 1.0 + ZoomEpsilon;

    /// <param name="src">Gambar sumber; tidak pernah diubah.</param>
    /// <param name="dst">Keluaran; panjang minimal w*h*4. Tidak boleh sama dengan <paramref name="src"/>.</param>
    public void Process(byte[] src, int w, int h, FilterSettings filters, double zoom, byte[] dst)
    {
        var length = checked(w * h * 4);
        if (w < 1 || h < 1) throw new ArgumentOutOfRangeException(nameof(w), "Ukuran gambar tidak valid.");
        if (src.Length < length || dst.Length < length) throw new ArgumentException("Buffer lebih kecil dari ukuran gambar.");
        if (ReferenceEquals(src, dst)) throw new ArgumentException("Sumber dan keluaran harus berbeda.");

        var doZoom = zoom > 1.0 + ZoomEpsilon;
        var doColor = filters.HasColorAdjustment;
        var doSharp = filters.Sharpness > 0;
        var stages = (doZoom ? 1 : 0) + (doColor ? 1 : 0) + (doSharp ? 1 : 0);
        if (stages == 0)
        {
            Buffer.BlockCopy(src, 0, dst, 0, length);
            return;
        }

        EnsureTemp(ref _tmpA, length);
        EnsureTemp(ref _tmpB, length);
        var current = src;
        var remaining = stages;

        byte[] Target()
        {
            if (remaining == 1) return dst;
            return ReferenceEquals(current, _tmpA) ? _tmpB : _tmpA;
        }

        if (doZoom)
        {
            var target = Target();
            ZoomCrop(current, target, w, h, zoom);
            current = target;
            remaining--;
        }
        if (doColor)
        {
            var target = Target();
            ApplyColor(current, target, w, h, filters);
            current = target;
            remaining--;
        }
        if (doSharp)
        {
            var target = Target();
            Sharpen(current, target, w, h, filters.Sharpness);
            current = target;
            remaining--;
        }
    }

    private static void EnsureTemp(ref byte[] buffer, int length)
    {
        if (buffer.Length < length) buffer = new byte[length];
    }

    // ------------------------------------------------------------------ Zoom digital

    private void ZoomCrop(byte[] src, byte[] dst, int w, int h, double zoom)
    {
        if (_xi.Length < w) { _xi = new int[w]; _xw = new int[w]; _xo0 = new int[w]; _xo1 = new int[w]; }
        if (_yi.Length < h) { _yi = new int[h]; _yw = new int[h]; }
        Axis(w, zoom, _xi, _xw);
        Axis(h, zoom, _yi, _yw);
        for (var x = 0; x < w; x++) { _xo0[x] = _xi[x] * 4; _xo1[x] = Math.Min(_xi[x] + 1, w - 1) * 4; }
        var xo0 = _xo0; var xo1 = _xo1; var xw = _xw; var yi = _yi; var yw = _yw;
        var stride = w * 4;

        Parallel.For(0, h, y =>
        {
            var r0 = src.AsSpan(yi[y] * stride, stride);
            var r1 = src.AsSpan(Math.Min(yi[y] + 1, h - 1) * stride, stride);
            var o = dst.AsSpan(y * stride, stride);
            var fy = yw[y];
            var gy = 256 - fy;
            for (var x = 0; x < w; x++)
            {
                var a = xo0[x];
                var b = xo1[x];
                var fx = xw[x];
                var gx = 256 - fx;
                var k = x * 4;
                o[k] = (byte)(((r0[a] * gx + r0[b] * fx) * gy + (r1[a] * gx + r1[b] * fx) * fy + 32768) >> 16);
                o[k + 1] = (byte)(((r0[a + 1] * gx + r0[b + 1] * fx) * gy + (r1[a + 1] * gx + r1[b + 1] * fx) * fy + 32768) >> 16);
                o[k + 2] = (byte)(((r0[a + 2] * gx + r0[b + 2] * fx) * gy + (r1[a + 2] * gx + r1[b + 2] * fx) * fy + 32768) >> 16);
                o[k + 3] = (byte)(((r0[a + 3] * gx + r0[b + 3] * fx) * gy + (r1[a + 3] * gx + r1[b + 3] * fx) * fy + 32768) >> 16);
            }
        });
    }

    /// <summary>Peta koordinat tujuan -> indeks sumber + bobot 0..256 untuk satu sumbu; wilayah sumber adalah crop tengah selebar size/zoom.</summary>
    private static void Axis(int size, double zoom, int[] index, int[] weight)
    {
        var span = size / zoom;
        var start = (size - span) / 2.0;
        for (var i = 0; i < size; i++)
        {
            var s = start + (i + 0.5) * span / size - 0.5;
            s = Math.Clamp(s, 0.0, size - 1.0);
            var floor = (int)Math.Floor(s);
            index[i] = floor;
            weight[i] = (int)Math.Round((s - floor) * 256.0);
        }
    }

    // ------------------------------------------------------------------ Warna

    private void BuildLut(FilterSettings f)
    {
        if (f == _lutFor) return;
        var k = f.Temperature / 100.0;
        var gainR = 1.0 + 0.25 * k;
        var gainB = 1.0 - 0.25 * k;
        var brightness = f.Brightness / 200.0;
        var contrast = f.Contrast / 100.0;
        var invGamma = 1.0 / f.Gamma;
        for (var v = 0; v < 256; v++)
        {
            _lutR[v] = Channel(v, gainR);
            _lutG[v] = Channel(v, 1.0);
            _lutB[v] = Channel(v, gainB);
        }
        _lutFor = f;

        byte Channel(int value, double gain)
        {
            var x = value / 255.0 * gain + brightness;
            x = (x - 0.5) * contrast + 0.5;
            x = Math.Clamp(x, 0.0, 1.0);
            x = Math.Pow(x, invGamma);
            return (byte)Math.Round(Math.Clamp(x, 0.0, 1.0) * 255.0);
        }
    }

    private void ApplyColor(byte[] src, byte[] dst, int w, int h, FilterSettings f)
    {
        BuildLut(f);
        var lutB = _lutB; var lutG = _lutG; var lutR = _lutR;
        var sat = (int)Math.Round(f.Saturation * 256.0 / 100.0);
        var adjustSat = f.Saturation != FilterSettings.SaturationDefault;
        var stride = w * 4;

        Parallel.For(0, h, y =>
        {
            // Satu piksel BGRA = satu uint little-endian (B di byte terendah): satu baca dan satu tulis per piksel.
            var s = MemoryMarshal.Cast<byte, uint>(src.AsSpan(y * stride, stride));
            var d = MemoryMarshal.Cast<byte, uint>(dst.AsSpan(y * stride, stride));
            if (!adjustSat)
            {
                for (var x = 0; x < s.Length; x++)
                {
                    var p = s[x];
                    d[x] = (p & 0xFF000000u) | ((uint)lutR[(p >> 16) & 0xFF] << 16) | ((uint)lutG[(p >> 8) & 0xFF] << 8) | lutB[p & 0xFF];
                }
                return;
            }
            if (sat <= 256)
            {
                // Desaturasi: hasil selalu di antara luma dan kanal asli, jadi tidak mungkin keluar 0..255 (tanpa clamp).
                for (var x = 0; x < s.Length; x++)
                {
                    var p = s[x];
                    int b = lutB[p & 0xFF];
                    int g = lutG[(p >> 8) & 0xFF];
                    int r = lutR[(p >> 16) & 0xFF];
                    var luma = (r * 77 + g * 150 + b * 29) >> 8;
                    r = luma + (((r - luma) * sat) >> 8);
                    g = luma + (((g - luma) * sat) >> 8);
                    b = luma + (((b - luma) * sat) >> 8);
                    d[x] = (p & 0xFF000000u) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
                }
                return;
            }
            for (var x = 0; x < s.Length; x++)
            {
                var p = s[x];
                int b = lutB[p & 0xFF];
                int g = lutG[(p >> 8) & 0xFF];
                int r = lutR[(p >> 16) & 0xFF];
                var luma = (r * 77 + g * 150 + b * 29) >> 8;
                r = Clamp(luma + (((r - luma) * sat) >> 8));
                g = Clamp(luma + (((g - luma) * sat) >> 8));
                b = Clamp(luma + (((b - luma) * sat) >> 8));
                d[x] = (p & 0xFF000000u) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
            }
        });
    }

    // ------------------------------------------------------------------ Sharpness

    private static void Sharpen(byte[] src, byte[] dst, int w, int h, int sharpness)
    {
        var amount = (int)Math.Round(sharpness / 100.0 * 1.5 * 256.0);
        var stride = w * 4;

        Parallel.For(0, h, () => new int[stride], (y, _, col) =>
        {
            var rowM = src.AsSpan(Math.Max(y - 1, 0) * stride, stride);
            var rowC = src.AsSpan(y * stride, stride);
            var rowP = src.AsSpan(Math.Min(y + 1, h - 1) * stride, stride);
            var o = dst.AsSpan(y * stride, stride);

            // Jumlah vertikal 3 baris sekali per baris; jumlah 3x3 = tiga entri bersebelahan dari sini.
            var c = col.AsSpan(0, stride);
            for (var k = 0; k < c.Length; k++) c[k] = rowM[k] + rowC[k] + rowP[k];

            SharpenPixel(rowM, rowC, rowP, o, 0, w, amount);
            for (var x = 1; x < w - 1; x++)
            {
                var k = x * 4;
                var b0 = rowC[k]; var g0 = rowC[k + 1]; var r0 = rowC[k + 2];
                o[k] = (byte)Clamp(b0 + (9 * b0 - (c[k - 4] + c[k] + c[k + 4])) * amount / 2304);
                o[k + 1] = (byte)Clamp(g0 + (9 * g0 - (c[k - 3] + c[k + 1] + c[k + 5])) * amount / 2304);
                o[k + 2] = (byte)Clamp(r0 + (9 * r0 - (c[k - 2] + c[k + 2] + c[k + 6])) * amount / 2304);
                o[k + 3] = rowC[k + 3];
            }
            if (w > 1) SharpenPixel(rowM, rowC, rowP, o, w - 1, w, amount);
            return col;
        }, _ => { });
    }

    /// <summary>Piksel tepi: koordinat tetangga dijepit (tepi gambar diperlakukan berulang).</summary>
    private static void SharpenPixel(ReadOnlySpan<byte> rowM, ReadOnlySpan<byte> rowC, ReadOnlySpan<byte> rowP, Span<byte> o, int x, int w, int amount)
    {
        var xm = Math.Max(x - 1, 0) * 4;
        var xc = x * 4;
        var xp = Math.Min(x + 1, w - 1) * 4;
        for (var c = 0; c < 3; c++)
        {
            var center = rowC[xc + c];
            var sum = rowM[xm + c] + rowM[xc + c] + rowM[xp + c] + rowC[xm + c] + center + rowC[xp + c] + rowP[xm + c] + rowP[xc + c] + rowP[xp + c];
            o[xc + c] = (byte)Clamp(center + (9 * center - sum) * amount / 2304);
        }
        o[xc + 3] = rowC[xc + 3];
    }

    private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;
}
