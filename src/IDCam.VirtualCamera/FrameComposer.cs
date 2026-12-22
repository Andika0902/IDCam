using System.Runtime.InteropServices;

namespace IDCam.VirtualCamera;

/// <summary>
/// Menyusun frame kamera (BGRA) menjadi kanvas berukuran tetap untuk kamera virtual: rotasi dan cermin yang sama dengan preview, lalu letterbox
/// (proporsi dijaga, bilah hitam) dengan skala bilinear. Ukuran kanvas sama dengan frame = salinan langsung. Satu instans dipakai satu thread.
/// </summary>
public sealed class FrameComposer
{
    private byte[] _transformed = Array.Empty<byte>();
    private int[] _columns = Array.Empty<int>();
    private int[] _rows = Array.Empty<int>();
    private int _scaleSourceWidth, _scaleSourceHeight, _scaleWidth, _scaleHeight;

    private readonly bool _cropToCanvas;

    public FrameComposer(int canvasWidth, int canvasHeight, bool cropToCanvas = false)
    {
        if (canvasWidth < 2 || canvasHeight < 2 || canvasWidth > VirtualCameraProtocol.MaxWidth || canvasHeight > VirtualCameraProtocol.MaxHeight)
            throw new ArgumentOutOfRangeException(nameof(canvasWidth), "Ukuran kanvas di luar rentang protokol.");
        Width = canvasWidth & ~1;
        Height = canvasHeight & ~1;
        _cropToCanvas = cropToCanvas;
        Canvas = new byte[Width * Height * 4];
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Hasil terakhir <see cref="Compose"/>: BGRA, Width*Height*4 byte.</summary>
    public byte[] Canvas { get; }

    /// <summary>Persegi tempat gambar sw x sh dimuat utuh di kanvas dw x dh, di tengah; x, y, w, h genap. Sama dengan FitRect di native.</summary>
    public static (int X, int Y, int W, int H) FitRect(int sw, int sh, int dw, int dh)
    {
        long w, h;
        if ((long)sw * dh >= (long)sh * dw)
        {
            w = dw;
            h = (long)dw * sh / sw;
        }
        else
        {
            h = dh;
            w = (long)dh * sw / sh;
        }
        var fw = Math.Min(Math.Max(2, (int)w & ~1), dw & ~1);
        var fh = Math.Min(Math.Max(2, (int)h & ~1), dh & ~1);
        return (((dw - fw) / 2) & ~1, ((dh - fh) / 2) & ~1, fw, fh);
    }

    /// <param name="rotation">0, 90, 180, atau 270 (searah jarum jam, seperti preview). Cermin dikenakan lebih dulu, lalu rotasi.</param>
    public void Compose(ReadOnlySpan<byte> source, int width, int height, int rotation, bool mirror)
    {
        if (width < 2 || height < 2 || source.Length != width * height * 4) throw new ArgumentException("Frame sumber tidak valid.", nameof(source));
        if (rotation is not (0 or 90 or 180 or 270)) throw new ArgumentOutOfRangeException(nameof(rotation));

        ReadOnlySpan<byte> image = source;
        var iw = width;
        var ih = height;
        if (rotation != 0 || mirror)
        {
            Transform(source, width, height, rotation, mirror, out iw, out ih);
            image = _transformed.AsSpan(0, iw * ih * 4);
        }

        if (iw == Width && ih == Height)
        {
            image.CopyTo(Canvas);
            return;
        }

        if (!_cropToCanvas)
        {
            // Alfa 255 pada bilah hitam.
            MemoryMarshal.Cast<byte, uint>(Canvas.AsSpan()).Fill(0xFF000000u);
        }
        ScaleInto(image, iw, ih);
    }

    private void Transform(ReadOnlySpan<byte> source, int sw, int sh, int rotation, bool mirror, out int rw, out int rh)
    {
        rw = rotation is 90 or 270 ? sh : sw;
        rh = rotation is 90 or 270 ? sw : sh;
        var length = rw * rh * 4;
        if (_transformed.Length < length) _transformed = new byte[length];

        var src = MemoryMarshal.Cast<byte, uint>(source);
        var dst = MemoryMarshal.Cast<byte, uint>(_transformed.AsSpan(0, length));
        // Pemetaan dipindah keluar dari loop piksel: tiap baris keluaran memakai (awal, langkah) sumber yang tetap, tanpa switch per piksel.
        // Hasilnya identik dengan pemetaan per piksel sebelumnya (cermin lebih dulu, lalu rotasi).
        for (var ry = 0; ry < rh; ry++)
        {
            var row = dst.Slice(ry * rw, rw);
            int start, step;   // indeks sumber piksel (my * sw + sx) untuk rx = 0 dan perubahannya per rx
            switch (rotation)
            {
                case 90:    // mx = ry, my = sh-1-rx
                {
                    var sx = mirror ? sw - 1 - ry : ry;
                    start = (sh - 1) * sw + sx;
                    step = -sw;
                    break;
                }
                case 180:   // mx = sw-1-rx, my = sh-1-ry
                {
                    var baseRow = (sh - 1 - ry) * sw;
                    if (mirror) { start = baseRow; step = 1; }
                    else { start = baseRow + sw - 1; step = -1; }
                    break;
                }
                case 270:   // mx = sw-1-ry, my = rx
                {
                    var mx = sw - 1 - ry;
                    var sx = mirror ? sw - 1 - mx : mx;
                    start = sx;
                    step = sw;
                    break;
                }
                default:    // mx = rx, my = ry
                {
                    var baseRow = ry * sw;
                    if (mirror) { start = baseRow + sw - 1; step = -1; }
                    else { start = baseRow; step = 1; }
                    break;
                }
            }
            if (step == 1) src.Slice(start, rw).CopyTo(row);
            else
            {
                var index = start;
                for (var rx = 0; rx < rw; rx++, index += step) row[rx] = src[index];
            }
        }
    }

    private void ScaleInto(ReadOnlySpan<byte> image, int iw, int ih)
    {
        int cropX = 0, cropY = 0, sw = iw, sh = ih;
        int x0, y0, rw, rh;
        if (_cropToCanvas)
        {
            // Potong bagian tengah setelah rotasi agar rasio keluaran sama dengan preview.
            if ((long)iw * Height > (long)ih * Width)
                sw = Math.Max(1, (int)((long)ih * Width / Height));
            else
                sh = Math.Max(1, (int)((long)iw * Height / Width));
            cropX = (iw - sw) / 2;
            cropY = (ih - sh) / 2;
            (x0, y0, rw, rh) = (0, 0, Width, Height);
        }
        else
            (x0, y0, rw, rh) = FitRect(iw, ih, Width, Height);

        if (sw == rw && sh == rh)
        {
            for (var y = 0; y < rh; y++)
                image.Slice(((y + cropY) * iw + cropX) * 4, rw * 4)
                    .CopyTo(Canvas.AsSpan(((y + y0) * Width + x0) * 4, rw * 4));
            return;
        }

        // Peta horizontal dan vertikal dipakai ulang selama dimensi sumber/tujuan tidak berubah.
        // Ini menghilangkan pembagian integer per piksel/baris pada setiap frame kamera.
        if (_scaleSourceWidth != sw || _scaleSourceHeight != sh || _scaleWidth != rw || _scaleHeight != rh)
        {
            if (_columns.Length < rw * 3) _columns = new int[rw * 3];
            if (_rows.Length < rh * 3) _rows = new int[rh * 3];

            for (var x = 0; x < rw; x++)
            {
                var position = (2L * x + 1) * sw * 65536 / (2L * rw) - 32768;
                position = Math.Clamp(position, 0, (long)(sw - 1) * 65536);
                var left = (int)(position >> 16);
                _columns[x] = left;
                _columns[rw + x] = Math.Min(left + 1, sw - 1);
                _columns[2 * rw + x] = (int)((position >> 8) & 0xFF);
            }

            for (var y = 0; y < rh; y++)
            {
                var position = (2L * y + 1) * sh * 65536 / (2L * rh) - 32768;
                position = Math.Clamp(position, 0, (long)(sh - 1) * 65536);
                var top = (int)(position >> 16);
                _rows[y] = top;
                _rows[rh + y] = Math.Min(top + 1, sh - 1);
                _rows[2 * rh + y] = (int)((position >> 8) & 0xFF);
            }
            _scaleSourceWidth = sw;
            _scaleSourceHeight = sh;
            _scaleWidth = rw;
            _scaleHeight = rh;
        }

        for (var y = 0; y < rh; y++)
        {
            var top = _rows[y] + cropY;
            var bottom = _rows[rh + y] + cropY;
            var wy = _rows[2 * rh + y];
            var rowTop = image.Slice(top * iw * 4, iw * 4);
            var rowBottom = image.Slice(bottom * iw * 4, iw * 4);
            var output = Canvas.AsSpan(((y0 + y) * Width + x0) * 4, rw * 4);

            for (var x = 0; x < rw; x++)
            {
                var wx = _columns[2 * rw + x];
                var l = (_columns[x] + cropX) * 4;
                var r = (_columns[rw + x] + cropX) * 4;
                for (var k = 0; k < 3; k++)
                {
                    var upper = rowTop[l + k] * (256 - wx) + rowTop[r + k] * wx;
                    var lower = rowBottom[l + k] * (256 - wx) + rowBottom[r + k] * wx;
                    output[x * 4 + k] = (byte)((upper * (256 - wy) + lower * wy + 32768) >> 16);
                }
                output[x * 4 + 3] = 255;
            }
        }
    }
}
