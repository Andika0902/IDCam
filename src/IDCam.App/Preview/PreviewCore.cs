using System.Diagnostics;

namespace IDCam.App.Preview;

/// <summary>
/// Logika serah-terima gambar decoder (thread latar) ke thread UI, tanpa WPF supaya urutannya bisa diuji secara deterministik.
/// <para>
/// Setiap <see cref="Clear"/> menaikkan <c>generasi</c>. Setiap <c>Flush</c> yang dijadwalkan membawa generasi saat dijadwalkan; Flush yang generasinya sudah lewat
/// kembali tanpa menggambar dan tanpa menyentuh status penjadwalan milik generasi baru. Flag <c>_hasPending</c> memastikan penukaran buffer hanya terjadi bila ada gambar
/// baru (tanpa itu, Flush kedua menukar balik dan menggambar buffer lama). Buffer <c>_producer</c> hanya dipakai producer;
/// <c>_pending</c> dipublikasikan lewat pertukaran singkat di dalam kunci, sedangkan <c>_render</c> hanya dibaca thread UI di luar kunci.
/// Karena setiap peran buffer ditukar di bawah kunci, producer, pending, dan render tidak pernah menulis/membaca buffer yang sama bersamaan.
/// Ukuran gambar disimpan bersama buffernya dan dibaca dalam kunci yang sama, dan gambar yang panjangnya tidak cocok dengan lebar x tinggi x 4 ditolak.
/// </para>
/// </summary>
internal sealed class PreviewCore
{
    private readonly object _gate = new();
    // Serializes frame producers while allowing the large BGRA copy to happen
    // outside _gate, so Flush/Clear only contend on short buffer swaps.
    private readonly object _producerGate = new();
    private readonly Action<Action> _post;                       // menjadwalkan ke thread UI; harus mempertahankan urutan (FIFO)
    private readonly Action<byte[], int, int> _draw;             // dipanggil di thread UI
    private readonly Action _clear;                              // dipanggil di thread UI
    private byte[] _pending = Array.Empty<byte>();
    private byte[] _render = Array.Empty<byte>();
    private byte[] _producer = Array.Empty<byte>();
    private int _width, _height;
    private bool _hasPending, _scheduled;
    private int _generation;
    private int _drawnGeneration;                                // hanya thread UI
    private long _skipped, _drawn;
    private long _copyTicks, _copyCount, _copyMaxTicks;

    public PreviewCore(Action<Action> post, Action<byte[], int, int> draw, Action clear)
    {
        _post = post;
        _draw = draw;
        _clear = clear;
    }

    public long Skipped => Interlocked.Read(ref _skipped);
    public long Drawn => Interlocked.Read(ref _drawn);
    public double CopyAverageMs
    {
        get
        {
            var count = Interlocked.Read(ref _copyCount);
            return count == 0 ? 0 : Interlocked.Read(ref _copyTicks) * 1000.0 / Stopwatch.Frequency / count;
        }
    }
    public double CopyMaxMs => Interlocked.Read(ref _copyMaxTicks) * 1000.0 / Stopwatch.Frequency;

    public void OnFrame(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)bgra.Length != (long)width * height * 4) return;

        lock (_producerGate)
        {
            int generation;
            lock (_gate) generation = _generation;

            // Copy into a producer-only buffer. The UI thread never reads this buffer;
            // only the short swap below publishes it as the pending frame.
            if (_producer.Length != bgra.Length) _producer = new byte[bgra.Length];
            var copyStarted = Stopwatch.GetTimestamp();
            bgra.CopyTo(_producer);
            var copyTicks = Stopwatch.GetTimestamp() - copyStarted;
            Interlocked.Add(ref _copyTicks, copyTicks);
            Interlocked.Increment(ref _copyCount);
            UpdateMax(ref _copyMaxTicks, copyTicks);

            var shouldPost = false;
            lock (_gate)
            {
                // A Clear that happened during the copy invalidates this old frame.
                if (generation != _generation) return;
                (_pending, _producer) = (_producer, _pending);
                _width = width;
                _height = height;
                _hasPending = true;
                if (_scheduled)
                {
                    Interlocked.Increment(ref _skipped);   // scheduled Flush will draw the newest pending frame
                }
                else
                {
                    _scheduled = true;
                    shouldPost = true;
                }
            }
            if (shouldPost) _post(() => Flush(generation));
        }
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

    public void Clear()
    {
        int generation;
        lock (_gate)
        {
            generation = ++_generation;
            _scheduled = false;
            _hasPending = false;
            _width = 0;
            _height = 0;
        }
        _post(() => ClearOnUi(generation));
    }

    private void Flush(int generation)
    {
        byte[] buffer;
        int width, height;
        lock (_gate)
        {
            if (generation != _generation) return;   // Flush basi dari sebelum Clear: bukan miliknya lagi, jangan gambar dan jangan ubah _scheduled
            _scheduled = false;
            if (!_hasPending) return;
            (_pending, _render) = (_render, _pending);
            _hasPending = false;
            buffer = _render;
            width = _width;
            height = _height;
        }
        _draw(buffer, width, height);   // di luar kunci
        _drawnGeneration = generation;
        Interlocked.Increment(ref _drawn);
    }

    private void ClearOnUi(int generation)
    {
        if (_drawnGeneration >= generation) return;   // gambar dari sesudah Clear ini sudah tampil; jangan menghapusnya
        _clear();
    }
}
