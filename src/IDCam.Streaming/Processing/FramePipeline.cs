using System.Diagnostics;
using IDCam.Core.Settings;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Diagnostics;
using Microsoft.Extensions.Logging;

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

    private static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(1);

    private readonly FrameHandler _output;
    private readonly FrameProcessor _processor = new();
    private readonly object _gate = new();      // melindungi slot masuk (_inbox, _hasFrame, ...); tidak pernah dipegang bersamaan dengan _deliver
    private readonly object _deliver = new();   // mengserialkan keluaran dan _lastDeliveredSeq; tidak pernah dipegang bersamaan dengan _gate
    private readonly Thread _worker;
    private readonly TimeSpan _shutdownTimeout;
    private readonly ILogger? _logger;
    private int _metricsLogQueued;
    private static readonly TimeSpan MetricsInterval = TimeSpan.FromSeconds(5);
    private Settings _settings = new(FilterSettings.Default, 1.0, false);   // filter OFF secara default

    private byte[] _inbox = Array.Empty<byte>();
    private byte[] _work = Array.Empty<byte>();
    private byte[] _result = Array.Empty<byte>();
    private int _inWidth, _inHeight;
    private bool _hasFrame;
    private long _inSeq;                     // nomor urut gambar di _inbox (diberikan saat Submit, bukan dibaca ulang oleh worker)
    private int _inGeneration;               // generasi saat gambar di _inbox masuk
    private long _seq;                       // HANYA diubah lewat Interlocked.Increment, di kedua jalur
    private long _lastDeliveredSeq;          // dijaga _deliver: gambar yang lebih lama dari yang sudah tampil tidak pernah ditampilkan
    private int _generation;                 // naik pada Reset() (Interlocked); dibaca dengan Volatile.Read
    private long _dropped;
    private long _processed;
    private long _processingFailures;
    private volatile bool _disposed;         // ditulis di dalam _gate

    /// <summary>Metrik agregat jalur ini (frame diproses, dibuang, waktu zoom/filter, waktu serah ke preview).</summary>
    public StreamMetrics Metrics { get; }

    /// <summary>
    /// Titik sinkronisasi untuk tes: dipanggil tepat sebelum kunci keluaran diambil, sesudah nomor urut dan generasi gambar ditetapkan,
    /// di thread yang akan menyerahkan gambar (thread decoder untuk jalur langsung, thread worker untuk jalur pemrosesan). Null di produksi.
    /// </summary>
    internal Action? BeforeDeliverHook { get; set; }

    /// <summary>False bila <see cref="Dispose"/> kehabisan waktu menunggu worker/keluaran yang sedang berjalan (mis. keluaran tersangkut). Hanya bermakna setelah Dispose.</summary>
    public bool ShutdownWasClean { get; private set; } = true;

    public FramePipeline(FrameHandler output, StreamMetrics? metrics = null, ILogger? logger = null)
        : this(output, metrics, DefaultShutdownTimeout, logger) { }

    internal FramePipeline(FrameHandler output, StreamMetrics? metrics, TimeSpan shutdownTimeout, ILogger? logger = null)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _shutdownTimeout = shutdownTimeout;
        Metrics = metrics ?? new StreamMetrics();
        _logger = logger;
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
    /// karena gambar langsung yang lebih baru selalu mengalahkan gambar terproses yang lebih lama (lihat <c>_lastDeliveredSeq</c>).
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

    /// <summary>Jumlah kegagalan pemrosesan frame; kegagalan tidak lagi hilang tanpa jejak.</summary>
    public long ProcessingFailures => Interlocked.Read(ref _processingFailures);

    /// <summary>
    /// Dipanggil dari thread decoder. <paramref name="bgra"/> hanya berlaku selama pemanggilan. Kedua jalur (langsung dan pemrosesan) memakai aturan yang sama:
    /// generasi dibaca di awal pemanggilan, nomor urut diberikan lewat <see cref="Interlocked.Increment(ref long)"/>, dan penyerahan memeriksa keduanya di dalam kunci keluaran.
    /// </summary>
    public void Submit(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (_disposed) return;
        if (width <= 0 || height <= 0 || (long)bgra.Length != (long)width * height * 4)
        {
            Dropped1();
            return;
        }
        var generation = Volatile.Read(ref _generation);
        var seq = Interlocked.Increment(ref _seq);
        var settings = Volatile.Read(ref _settings);
        if (IsIdentitySettings(settings))
        {
            if (!TryDeliver(seq, generation, bgra, width, height, processedWith: null, processTicks: 0)) Dropped1();
            return;
        }

        lock (_gate)
        {
            if (_disposed) return;
            if (_inbox.Length < bgra.Length) _inbox = new byte[bgra.Length];
            bgra.CopyTo(_inbox);
            _inWidth = width;
            _inHeight = height;
            _inSeq = seq;
            _inGeneration = generation;
            if (_hasFrame) Dropped1();   // gambar yang belum sempat dikerjakan digantikan yang terbaru
            _hasFrame = true;
            Metrics.SetPending(1);
            Monitor.Pulse(_gate);
        }
    }

    private void Dropped1()
    {
        Interlocked.Increment(ref _dropped);
        Metrics.OnFrameDropped();
    }

    /// <summary>
    /// Satu-satunya pintu keluar gambar. Di dalam kunci keluaran: gambar dibuang bila pipeline sudah ditutup, generasinya sudah lewat (Reset), nomor urutnya tidak lebih
    /// baru dari gambar yang sudah tampil, atau (jalur pemrosesan) filter dimatikan selagi gambar ini dikerjakan.
    /// </summary>
    private bool TryDeliver(long seq, int generation, ReadOnlySpan<byte> bgra, int width, int height, Settings? processedWith, long processTicks)
    {
        BeforeDeliverHook?.Invoke();
        lock (_deliver)
        {
            if (_disposed || generation != Volatile.Read(ref _generation) || seq <= _lastDeliveredSeq) return false;
            if (processedWith is not null && IsIdentitySettings(Volatile.Read(ref _settings)) && !IsIdentitySettings(processedWith)) return false;
            _lastDeliveredSeq = seq;
            var start = Stopwatch.GetTimestamp();
            _output(bgra, width, height);
            Metrics.OnFrameProcessed(processTicks, Stopwatch.GetTimestamp() - start);
            QueueMetricsReportIfDue();
            return true;
        }
    }

    private void QueueMetricsReportIfDue()
    {
        if (_logger is null || !_logger.IsEnabled(LogLevel.Information)
            || Interlocked.CompareExchange(ref _metricsLogQueued, 1, 0) != 0) return;
        if (!Metrics.TakeReportIfDue(MetricsInterval, out var report))
        {
            Volatile.Write(ref _metricsLogQueued, 0);
            return;
        }

        if (!ThreadPool.QueueUserWorkItem(static state =>
        {
            var (logger, metrics, pipeline) = ((ILogger Logger, StreamMetricsReport Report, FramePipeline Pipeline))state!;
            try
            {
                logger.LogInformation("FramePipeline per tahap: output {OutputFps:F1} FPS, dropped={Dropped}, pending={Pending}, processing avg/max={ProcessAvgMs:F2}/{ProcessMaxMs:F2} ms, callback output avg/max={DeliverAvgMs:F2}/{DeliverMaxMs:F2} ms",
                    metrics.DeliveredFps, metrics.FramesDropped, metrics.PendingFrames, metrics.ProcessAvgMs, metrics.ProcessMaxMs,
                    metrics.DeliverAvgMs, metrics.DeliverMaxMs);
            }
            finally { Volatile.Write(ref pipeline._metricsLogQueued, 0); }
        }, (_logger, report, this)))
            Volatile.Write(ref _metricsLogQueued, 0);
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
                seq = _inSeq;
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
                if (!TryDeliver(seq, generation, _result.AsSpan(0, length), w, h, s, processTicks)) Dropped1();
            }
            catch (Exception ex)
            {
                // Satu gambar gagal diproses tidak boleh mematikan pipeline; gambar berikutnya dicoba lagi.
                // Catat kegagalan tanpa membuat logger/alokasi pada jalur frame normal.
                Interlocked.Increment(ref _processingFailures);
                System.Diagnostics.Trace.TraceError("IDCam FramePipeline gagal memproses frame: {0}", ex);
            }
        }
    }

    /// <summary>
    /// Membuang gambar yang menunggu maupun yang sedang diproses, dan menjamin tidak ada gambar dari sebelum pemanggilan ini yang diserahkan ke keluaran
    /// setelah method ini kembali. Urutannya: (1) generasi dinaikkan, sehingga setiap penyerahan yang memeriksa generasi sesudahnya (jalur langsung maupun
    /// pemrosesan) membuang gambar bergenerasi lama; (2) penghalang di kunci keluaran, menunggu penyerahan yang sudah lolos pemeriksaan selesai; (3) slot masuk
    /// yang masih berisi gambar generasi lama dikosongkan. "Sebelum" berarti Submit yang membaca generasinya sebelum langkah (1); Submit yang baru membacanya sesudahnya
    /// dianggap gambar sesi baru. Pengaturan filter dan zoom tidak berubah; pipeline dan worker tetap hidup. Kunci tidak pernah dipegang bersamaan, jadi tidak ada
    /// urutan kunci yang bisa menemui jalan buntu; Reset dari dalam keluaran (thread yang sama) juga aman karena Monitor bisa dimasuki ulang.
    /// </summary>
    public void Reset()
    {
        var newGeneration = Interlocked.Increment(ref _generation);
        lock (_deliver) { }
        lock (_gate)
        {
            // Hanya gambar generasi lama yang dibuang; gambar generasi baru yang kebetulan sudah masuk tetap utuh.
            if (_hasFrame && _inGeneration != newGeneration)
            {
                Dropped1();
                _hasFrame = false;
                Metrics.SetPending(0);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Monitor.PulseAll(_gate);
        }
        // Dispose dari dalam keluaran (thread worker sendiri) tidak boleh menunggu dirinya; selain itu hasil Join diperiksa, bukan diabaikan.
        var joined = Thread.CurrentThread == _worker || _worker.Join(_shutdownTimeout);
        // Penghalang: keluaran yang sedang berjalan harus selesai; setelah ini _disposed (diperiksa di dalam _deliver) mencegah keluaran baru.
        var drained = Monitor.TryEnter(_deliver, _shutdownTimeout);
        if (drained) Monitor.Exit(_deliver);
        ShutdownWasClean = joined && drained;
    }

    /// <summary>True selama thread worker masih hidup (false setelah <see cref="Dispose"/> selesai). Untuk diagnosis dan tes.</summary>
    public bool IsWorkerAlive => _worker.IsAlive;
}
