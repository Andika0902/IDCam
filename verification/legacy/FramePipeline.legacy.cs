// IMPLEMENTASI LAMA (dari IDCam-updated.zip) + hanya titik uji (BeforeDeliverHook, ShutdownWasClean, ctor timeout) agar tes baru bisa dikompilasi.
// Timpa src/IDCam.Streaming/Processing/FramePipeline.cs dengan berkas ini untuk melihat tes regresi GAGAL pada logika lama.
using System.Diagnostics;
using IDCam.Core.Settings;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Diagnostics;

namespace IDCam.Streaming.Processing;

/// <summary>
/// Tahap "Frame Processing" antara decoder dan preview. Tanpa filter dan zoom digital, gambar diteruskan langsung (tanpa salinan, tanpa pindah thread):
/// biaya nol. Filter hanya dihitung bila saklar utama <see cref="FiltersEnabled"/> menyala (default mati); saat mati, nilai slider tetap tersimpan tetapi
/// seluruh tahap filter dilewati. Dengan pemrosesan, gambar terbaru disalin ke satu slot dan dikerjakan thread khusus; gambar yang belum sempat dikerjakan
/// digantikan yang lebih baru (tidak ada antrean), sehingga beban berat hanya menurunkan fps, bukan menambah latency. Gambar sumber dari
/// decoder tidak pernah diubah.
/// </summary>
public sealed class FramePipeline : IDisposable
{
    /// <summary>
    /// <paramref name="Filters"/> menyimpan nilai slider; <paramref name="FiltersEnabled"/> adalah saklar utama. Saat saklar mati nilai tetap tersimpan,
    /// tetapi pemrosesan hanya melihat <see cref="Effective"/> (netral), sehingga seluruh tahap filter benar-benar dilewati.
    /// </summary>
    private sealed record Settings(FilterSettings Filters, double Zoom, bool FiltersEnabled)
    {
        public FilterSettings Effective => FiltersEnabled ? Filters : FilterSettings.Default;
    }

    private readonly FrameHandler _output;
    private readonly FrameProcessor _processor = new();
    private readonly object _gate = new();
    private readonly object _deliver = new();   // mengserialkan pemanggilan keluaran dari thread decoder dan thread worker
    private readonly Thread _worker;
    private Settings _settings = new(FilterSettings.Default, 1.0, false);   // filter OFF secara default

    private byte[] _inbox = Array.Empty<byte>();
    private byte[] _work = Array.Empty<byte>();
    private byte[] _result = Array.Empty<byte>();
    private int _inWidth, _inHeight;
    private bool _hasFrame;
    private bool _disposed;
    private long _seq;
    private long _directSeq;
    private long _dropped;
    private long _processed;
    private int _generation;                 // naik pada Reset(): hasil dari generasi lama tidak pernah sampai ke keluaran
    private int _inGeneration;               // generasi saat gambar di _inbox masuk
    private volatile bool _disposedFlag;     // dibaca di jalur keluaran tanpa mengambil _gate

    /// <summary>Metrik agregat jalur ini (frame diproses, dibuang, waktu zoom/filter, waktu serah ke preview).</summary>
    public StreamMetrics Metrics { get; }

    internal Action? BeforeDeliverHook { get; set; }
    public bool ShutdownWasClean { get; private set; } = true;
    public FramePipeline(FrameHandler output, StreamMetrics? metrics = null) : this(output, metrics, TimeSpan.FromSeconds(1)) { }
    internal FramePipeline(FrameHandler output, StreamMetrics? metrics, TimeSpan shutdownTimeout)
    {
        _output = output;
        Metrics = metrics ?? new StreamMetrics();
        _worker = new Thread(Run) { IsBackground = true, Name = "IDCam.FramePipeline" };
        _worker.Start();
    }

    /// <summary>Nilai filter yang dipilih. Berlaku mulai gambar berikutnya, tetapi hanya dipakai bila <see cref="FiltersEnabled"/> menyala.</summary>
    public FilterSettings Filters
    {
        get => Volatile.Read(ref _settings).Filters;
        set { var clean = value.Clamped(); Update(s => s with { Filters = clean }); }
    }

    /// <summary>
    /// Saklar utama filter (default mati). Mati: gambar kamera diteruskan apa adanya dan nilai <see cref="Filters"/> tidak disentuh sama sekali.
    /// Menyala: <see cref="Filters"/> diterapkan. Perubahan berlaku mulai gambar berikutnya dan tidak menyentuh stream; urutan gambar tetap terjaga
    /// karena gambar langsung yang lebih baru selalu mengalahkan gambar terproses yang lebih lama (lihat <c>_directSeq</c>).
    /// </summary>
    public bool FiltersEnabled
    {
        get => Volatile.Read(ref _settings).FiltersEnabled;
        set => Update(s => s with { FiltersEnabled = value });
    }

    /// <summary>Filter yang benar-benar dipakai pemrosesan: <see cref="Filters"/> bila menyala, selain itu netral.</summary>
    public FilterSettings EffectiveFilters => Volatile.Read(ref _settings).Effective;

    /// <summary>Zoom digital 1,0 sampai <see cref="IDCam.Core.Imaging.ZoomMath.DigitalMax"/>; 1,0 = tanpa zoom.</summary>
    public double DigitalZoom
    {
        get => Volatile.Read(ref _settings).Zoom;
        set { var clamped = IDCam.Core.Imaging.ZoomMath.ClampDigital(value); Update(s => s with { Zoom = clamped }); }
    }

    public bool IsIdentity => IsIdentitySettings(Volatile.Read(ref _settings));

    private static bool IsIdentitySettings(Settings s) => FrameProcessor.IsIdentity(s.Effective, s.Zoom);

    /// <summary>Mengganti pengaturan secara atomik (compare-and-swap) agar dua penulis tidak saling menimpa bidang yang lain.</summary>
    private void Update(Func<Settings, Settings> change)
    {
        while (true)
        {
            var current = Volatile.Read(ref _settings);
            var next = change(current);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _settings, next, current), current)) return;
        }
    }

    /// <summary>Gambar yang dilewati karena gambar lebih baru sudah tiba sebelum sempat diproses.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public long Processed => Interlocked.Read(ref _processed);

    /// <summary>Dipanggil dari thread decoder. <paramref name="bgra"/> hanya berlaku selama pemanggilan.</summary>
    public void Submit(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (_disposedFlag) return;
        var settings = Volatile.Read(ref _settings);
        if (IsIdentitySettings(settings))
        {
            var seq = Interlocked.Increment(ref _seq);
            BeforeDeliverHook?.Invoke();
            lock (_deliver)
            {
                if (_disposedFlag) return;
                Volatile.Write(ref _directSeq, seq);   // gambar yang masih diproses sebelum ini tidak boleh tampil setelahnya
                var start = Stopwatch.GetTimestamp();
                _output(bgra, width, height);
                Metrics.OnFrameProcessed(0, Stopwatch.GetTimestamp() - start);
            }
            return;
        }

        lock (_gate)
        {
            if (_disposed) return;
            if (_inbox.Length < bgra.Length) _inbox = new byte[bgra.Length];
            bgra.CopyTo(_inbox);
            _inWidth = width;
            _inHeight = height;
            _seq++;
            _inGeneration = Volatile.Read(ref _generation);
            if (_hasFrame) { Interlocked.Increment(ref _dropped); Metrics.OnFrameDropped(); }   // gambar yang belum sempat dikerjakan digantikan yang terbaru
            _hasFrame = true;
            Metrics.SetPending(1);
            Monitor.Pulse(_gate);
        }
    }

    private void Run()
    {
        while (true)
        {
            int w, h, generation;
            long seq;
            lock (_gate)
            {
                while (!_hasFrame && !_disposed) Monitor.Wait(_gate);
                if (_disposed) return;
                (_inbox, _work) = (_work, _inbox);
                w = _inWidth;
                h = _inHeight;
                seq = _seq;
                generation = _inGeneration;
                _hasFrame = false;
                Metrics.SetPending(0);
            }

            try
            {
                var length = w * h * 4;
                if (_result.Length < length) _result = new byte[length];
                var s = Volatile.Read(ref _settings);
                var started = Stopwatch.GetTimestamp();
                _processor.Process(_work, w, h, s.Effective, s.Zoom, _result);
                var processTicks = Stopwatch.GetTimestamp() - started;
                Interlocked.Increment(ref _processed);
                BeforeDeliverHook?.Invoke();
                lock (_deliver)
                {
                    // Hasil yang sudah tidak berlaku dibuang: filter dimatikan selagi gambar ini diproses (gambar berikutnya sudah langsung),
                    // sesi berganti (Reset), atau pipeline sudah ditutup.
                    var now = Volatile.Read(ref _settings);
                    var superseded = IsIdentitySettings(now) && !IsIdentitySettings(s);
                    var stale = generation != Volatile.Read(ref _generation) || _disposedFlag;
                    if (seq > Volatile.Read(ref _directSeq) && !superseded && !stale)
                    {
                        var delivered = Stopwatch.GetTimestamp();
                        _output(_result.AsSpan(0, length), w, h);
                        Metrics.OnFrameProcessed(processTicks, Stopwatch.GetTimestamp() - delivered);
                    }
                    else
                    {
                        Interlocked.Increment(ref _dropped);
                        Metrics.OnFrameDropped();
                    }
                }
            }
            catch (Exception)
            {
                // Satu gambar gagal diproses tidak boleh mematikan pipeline; gambar berikutnya dicoba lagi.
            }
        }
    }

    /// <summary>
    /// Membuang gambar yang menunggu maupun yang sedang diproses, dan menjamin tidak ada gambar dari sebelum pemanggilan ini yang diserahkan ke keluaran
    /// setelah method ini kembali. Dipanggil saat sesi berakhir atau kamera diganti (setelah decoder lama berhenti), agar gambar lama tidak muncul
    /// di sesi berikutnya. Pengaturan filter dan zoom tidak berubah; pipeline dan thread worker-nya tetap hidup.
    /// </summary>
    public void Reset()
    {
        Interlocked.Increment(ref _generation);
        lock (_gate)
        {
            if (_hasFrame) { Interlocked.Increment(ref _dropped); Metrics.OnFrameDropped(); }
            _hasFrame = false;
            Metrics.SetPending(0);
        }
        // Penghalang: bila worker sedang menyerahkan gambar generasi lama, tunggu sampai selesai. Setelah ini setiap penyerahan memeriksa generasi baru.
        lock (_deliver) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _disposedFlag = true;
            Monitor.PulseAll(_gate);
        }
        _worker.Join(TimeSpan.FromSeconds(1));
        lock (_deliver) { }
        ShutdownWasClean = !_worker.IsAlive;   // setelah ini tidak ada keluaran yang sedang berjalan, dan _disposedFlag mencegah yang baru
    }

    /// <summary>True selama thread worker masih hidup (false setelah <see cref="Dispose"/> selesai). Untuk diagnosis dan tes.</summary>
    public bool IsWorkerAlive => _worker.IsAlive;
}
