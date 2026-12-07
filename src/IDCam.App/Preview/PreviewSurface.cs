using System.Windows;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace IDCam.App.Preview;

/// <summary>
/// Jembatan decoder (thread latar) ke WPF. Gambar disalin ke satu buffer "terbaru" dan digambar ke WriteableBitmap di UI thread;
/// gambar yang tidak sempat digambar dilewati, jadi UI yang lambat tidak pernah menumpuk antrean (paling banyak satu <c>Flush</c> tertunda).
/// <para>
/// Ada dua buffer: <c>_pending</c> ditulis thread decoder, <c>_render</c> dibaca UI thread. <c>WritePixels</c> (salinan beberapa MB) berjalan DI LUAR
/// kunci, jadi thread decoder tidak pernah menunggu UI thread menggambar; kunci hanya melindungi penukaran buffer.
/// </para>
/// </summary>
public sealed class PreviewSurface
{
    private readonly PreviewCore _core;
    private WriteableBitmap? _bitmap;   // hanya disentuh UI thread
    private long _writeTicks, _writeCount, _writeMaxTicks;

    public PreviewSurface(Dispatcher dispatcher)
    {
        // Semua jadwal memakai prioritas yang sama sehingga urutan Flush dan Clear terjaga (FIFO per prioritas).
        _core = new PreviewCore(action => dispatcher.BeginInvoke(DispatcherPriority.Render, action), Draw, ClearBitmap);
    }

    /// <summary>Dipicu di UI thread ketika bitmap baru dibuat (ukuran berubah) atau dikosongkan (null).</summary>
    public event Action<ImageSource?>? SourceChanged;

    /// <summary>Gambar yang ditimpa gambar lebih baru sebelum UI sempat menggambarnya (UI lebih lambat dari decoder).</summary>
    public long Skipped => _core.Skipped;

    /// <summary>Gambar yang benar-benar ditulis ke bitmap.</summary>
    public long Drawn => _core.Drawn;
    public double BufferCopyAverageMs => _core.CopyAverageMs;
    public double BufferCopyMaxMs => _core.CopyMaxMs;
    public double WritePixelsAverageMs
    {
        get
        {
            var count = Interlocked.Read(ref _writeCount);
            return count == 0 ? 0 : Interlocked.Read(ref _writeTicks) * 1000.0 / Stopwatch.Frequency / count;
        }
    }
    public double WritePixelsMaxMs => Interlocked.Read(ref _writeMaxTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>Dipanggil dari thread decoder. Buffer <paramref name="bgra"/> hanya berlaku selama pemanggilan, jadi disalin di sini.</summary>
    public void OnFrame(ReadOnlySpan<byte> bgra, int width, int height) => _core.OnFrame(bgra, width, height);

    public void Clear() => _core.Clear();

    private void Draw(byte[] buffer, int width, int height)
    {
        var created = false;
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            created = true;
        }
        var started = Stopwatch.GetTimestamp();
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), buffer, width * 4, 0);
        var elapsed = Stopwatch.GetTimestamp() - started;
        Interlocked.Add(ref _writeTicks, elapsed);
        Interlocked.Increment(ref _writeCount);
        UpdateMax(ref _writeMaxTicks, elapsed);
        if (created) SourceChanged?.Invoke(_bitmap);
    }

    private static void UpdateMax(ref long target, long value)
    {
        var current = Interlocked.Read(ref target);
        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);
            if (observed == current) return;
            current = observed;
        }
    }

    private void ClearBitmap()
    {
        _bitmap = null;
        SourceChanged?.Invoke(null);
    }
}
