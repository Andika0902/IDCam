using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace IDCam.VirtualCamera;

public enum VirtualCameraState { Off, Starting, Active, Failed }

/// <summary>Penyebab kegagalan; App menerjemahkannya ke teks yang sesuai bahasa. Rincian teknis hanya masuk log.</summary>
public enum VirtualCameraIssue { None, DriverFilesMissing, DriverInstallFailed, SharedMemoryFailed }

public sealed record VirtualCameraStatus(VirtualCameraState State, VirtualCameraIssue Issue = VirtualCameraIssue.None)
{
    public static readonly VirtualCameraStatus Off = new(VirtualCameraState.Off);
}

/// <summary>Ukuran kanvas dan frame rate nominal yang ditawarkan ke aplikasi tujuan, serta rotasi/cermin awal.</summary>
public sealed record VirtualCameraOptions(int Width, int Height, int FrameRate, int Rotation, bool Mirror)
{
    public bool CropToCanvas { get; init; }
}

/// <summary>Snapshot metrik jalur Virtual Camera. Durasi adalah waktu kerja internal, bukan end-to-end latency.</summary>
public sealed record VirtualCameraMetricsSnapshot(
    long SubmittedFrames, long ReplacedFrames, long WrittenFrames, long WriterFailures, int PendingFrames,
    double SubmitLockWaitAverageMs, double SubmitLockWaitMaxMs,
    double SubmitCopyAverageMs, double WriterAverageMs, double WriterMaxMs);

public interface IVirtualCameraService : IAsyncDisposable
{
    VirtualCameraStatus Status { get; }

    /// <summary>Dipicu pada thread latar setiap status berubah.</summary>
    event EventHandler<VirtualCameraStatus>? StatusChanged;

    /// <summary>
    /// Memastikan driver terpasang (memasangnya bila perlu) lalu membuka memori bersama; setelah ini aplikasi tujuan menerima frame dari <see cref="Submit"/>.
    /// Tidak melempar exception: kegagalan dilaporkan lewat <see cref="Status"/>. Permintaan yang disusul <see cref="StopAsync"/> atau permintaan lebih baru dilewati.
    /// </summary>
    Task<VirtualCameraStatus> StartAsync(VirtualCameraOptions options, CancellationToken cancellationToken = default);

    /// <summary>Menghentikan pengiriman. Aplikasi tujuan kembali menampilkan layar "menunggu kamera"; perangkat tetap terdaftar.</summary>
    Task StopAsync();

    /// <summary>Dipanggil dari thread pipeline untuk setiap frame (BGRA). Murah dan aman dipanggil kapan pun; frame disalin dan tidak pernah menahan pemanggil.</summary>
    void Submit(ReadOnlySpan<byte> bgra, int width, int height);

    /// <summary>Rotasi (0/90/180/270) dan cermin berlaku mulai frame berikutnya.</summary>
    void SetTransform(int rotation, bool mirror);

    DriverState CheckDriver();
    Task<DriverResult> InstallDriverAsync(CancellationToken cancellationToken = default);
    Task<DriverResult> UninstallDriverAsync(CancellationToken cancellationToken = default);
}

public sealed class VirtualCameraService : IVirtualCameraService
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(400);

    /// <summary>Temporarily joins the Windows multimedia Capture scheduling class on the writer thread.</summary>
    private sealed class MmcssRegistration : IDisposable
    {
        private readonly IntPtr _handle;

        private MmcssRegistration(IntPtr handle) => _handle = handle;

        public static MmcssRegistration? TryCreate(ILogger logger)
        {
            try
            {
                var handle = AvSetMmThreadCharacteristics("Capture", out _);
                if (handle != IntPtr.Zero)
                {
                    logger.LogDebug("Virtual camera writer joined MMCSS Capture scheduling.");
                    return new MmcssRegistration(handle);
                }

                logger.LogDebug("Virtual camera writer could not join MMCSS Capture (Win32 error {Error}).",
                    System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException)
            {
                logger.LogDebug(ex, "MMCSS registration is unavailable; virtual camera writer keeps its default scheduling.");
            }
            return null;
        }

        public void Dispose()
        {
            if (!AvRevertMmThreadCharacteristics(_handle))
                System.Diagnostics.Trace.TraceWarning("MMCSS writer registration could not be reverted: Win32 error {0}.",
                    System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }

        [System.Runtime.InteropServices.DllImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr AvSetMmThreadCharacteristics(string taskName, out uint taskIndex);

        [System.Runtime.InteropServices.DllImport("avrt.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);
    }

    private readonly IVirtualCameraDriver _driver;
    private readonly ILogger<VirtualCameraService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Serializes producers, but keeps the large BGRA copy outside _frameLock so the
    // writer worker can take the latest frame while the next frame is being copied.
    private readonly object _submitLock = new();
    private readonly object _frameLock = new();

    private VirtualCameraStatus _status = VirtualCameraStatus.Off;
    private int _ticket;                       // naik pada setiap Start/Stop (diperiksa sebelum bekerja): permintaan usang dilewati
    private VirtualCameraOptions? _options;    // opsi sesi aktif
    private SharedFrameWriter? _writer;
    private Thread? _worker;
    private volatile bool _workerStop;
    private volatile bool _accepting;
    private volatile int _rotation;
    private volatile bool _mirror;

    private byte[] _inbox = Array.Empty<byte>();
    private byte[] _work = Array.Empty<byte>();
    // Private producer buffer. It is never read by the worker and can be filled
    // without holding _frameLock; it is swapped into _inbox only after the copy.
    private byte[] _staging = Array.Empty<byte>();
    private int _inWidth, _inHeight;
    private int _frameGeneration;
    private bool _hasFrame;
    private long _submittedFrames;
    private long _replacedFrames;
    private long _writtenFrames;
    private long _writerFailures;
    private long _submitLockWaitTicks;
    private long _submitLockWaitCount;
    private long _submitLockWaitMaxTicks;
    private long _submitCopyTicks;
    private long _submitCopyCount;
    private long _writerTicks;
    private long _writerCount;
    private long _writerMaxTicks;
    private long _composeTicks;
    private long _composeCount;
    private long _composeMaxTicks;
    private long _sharedWriteTicks;
    private long _sharedWriteCount;
    private long _sharedWriteMaxTicks;

    public VirtualCameraService(IVirtualCameraDriver driver, ILogger<VirtualCameraService> logger)
    {
        _driver = driver;
        _logger = logger;
    }

    public VirtualCameraStatus Status => Volatile.Read(ref _status);

    /// <summary>Snapshot counter dan durasi agregat; aman dibaca dari thread UI/diagnostik.</summary>
    public VirtualCameraMetricsSnapshot Metrics
    {
        get
        {
            var submitWaitCount = Interlocked.Read(ref _submitLockWaitCount);
            var copyCount = Interlocked.Read(ref _submitCopyCount);
            var writerCount = Interlocked.Read(ref _writerCount);
            int pending;
            lock (_frameLock) pending = _hasFrame ? 1 : 0;
            return new VirtualCameraMetricsSnapshot(
                Interlocked.Read(ref _submittedFrames), Interlocked.Read(ref _replacedFrames),
                Interlocked.Read(ref _writtenFrames), Interlocked.Read(ref _writerFailures), pending,
                submitWaitCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _submitLockWaitTicks)) / submitWaitCount,
                TicksToMs(Interlocked.Read(ref _submitLockWaitMaxTicks)),
                copyCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _submitCopyTicks)) / copyCount,
                writerCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _writerTicks)) / writerCount,
                TicksToMs(Interlocked.Read(ref _writerMaxTicks)));
        }
    }

    private static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public event EventHandler<VirtualCameraStatus>? StatusChanged;

    public DriverState CheckDriver() => _driver.Check();

    public Task<DriverResult> InstallDriverAsync(CancellationToken cancellationToken = default) => Task.Run(() => _driver.InstallAsync(cancellationToken), cancellationToken);

    public Task<DriverResult> UninstallDriverAsync(CancellationToken cancellationToken = default) => Task.Run(() => _driver.UninstallAsync(cancellationToken), cancellationToken);

    public void SetTransform(int rotation, bool mirror)
    {
        _rotation = rotation;
        _mirror = mirror;
    }

    public async Task<VirtualCameraStatus> StartAsync(VirtualCameraOptions options, CancellationToken cancellationToken = default)
    {
        var ticket = Interlocked.Increment(ref _ticket);   // sinkron, sebelum await: urutan panggilan terjaga
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (ticket != Volatile.Read(ref _ticket)) return Status;   // sudah disusul Stop atau Start yang lebih baru

            if (_options is not null && Status.State == VirtualCameraState.Active)
            {
                if (_options.Width == options.Width && _options.Height == options.Height && _options.FrameRate == options.FrameRate
                    && _options.CropToCanvas == options.CropToCanvas)
                {
                    SetTransform(options.Rotation, options.Mirror);
                    return Status;
                }
                TearDown();
            }

            Publish(new VirtualCameraStatus(VirtualCameraState.Starting));
            SetTransform(options.Rotation, options.Mirror);

            var state = await Task.Run(_driver.Check, cancellationToken).ConfigureAwait(false);
            if (state == DriverState.FilesMissing)
                return Publish(new VirtualCameraStatus(VirtualCameraState.Failed, VirtualCameraIssue.DriverFilesMissing));

            if (state != DriverState.Registered)
            {
                var install = await Task.Run(() => _driver.InstallAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                if (ticket != Volatile.Read(ref _ticket)) return Publish(VirtualCameraStatus.Off);
                if (!install.Success)
                {
                    _logger.LogWarning("Driver kamera virtual tidak terpasang: {Detail}", install.Detail);
                    return Publish(new VirtualCameraStatus(VirtualCameraState.Failed, VirtualCameraIssue.DriverInstallFailed));
                }
                _logger.LogInformation("Driver kamera virtual terpasang: {Detail}", install.Detail);
            }

            if (ticket != Volatile.Read(ref _ticket)) return Publish(VirtualCameraStatus.Off);

            try
            {
                var composer = new FrameComposer(options.Width, options.Height, options.CropToCanvas);
                var writer = SharedFrameWriter.Create(options.FrameRate);
                _logger.LogInformation("Shared memory kamera tersedia melalui mapping Global broker lintas sesi.");
                _writer = writer;
                _options = options;
                _workerStop = false;
                _accepting = true;
                _worker = new Thread(() => Run(composer, writer)) { IsBackground = true, Name = "IDCam.VirtualCamera" };
                _worker.Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or TimeoutException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Memori bersama kamera virtual tidak dapat dibuat.");
                TearDown();
                return Publish(new VirtualCameraStatus(VirtualCameraState.Failed, VirtualCameraIssue.SharedMemoryFailed));
            }

            _logger.LogInformation("Kamera virtual aktif: {Width}x{Height} @ {Fps} FPS.", options.Width, options.Height, options.FrameRate);
            return Publish(new VirtualCameraStatus(VirtualCameraState.Active));
        }
        catch (OperationCanceledException)
        {
            TearDown();
            return Publish(VirtualCameraStatus.Off);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        Interlocked.Increment(ref _ticket);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            TearDown();
            Publish(VirtualCameraStatus.Off);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public void Submit(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (!_accepting || width < 2 || height < 2
            || width > VirtualCameraProtocol.MaxWidth || height > VirtualCameraProtocol.MaxHeight
            || (long)bgra.Length != (long)width * height * 4) return;

        // The source span is only valid for this call. Copy it into a producer-owned
        // staging buffer, not the worker's inbox. This removes an 8 MiB (1080p) copy
        // from the critical section used by the writer thread.
        var submitWaitStarted = Stopwatch.GetTimestamp();
        lock (_submitLock)
        {
            var submitWait = Stopwatch.GetTimestamp() - submitWaitStarted;
            Interlocked.Add(ref _submitLockWaitTicks, submitWait);
            Interlocked.Increment(ref _submitLockWaitCount);
            UpdateMax(ref _submitLockWaitMaxTicks, submitWait);
            if (!_accepting) return;
            var generation = Volatile.Read(ref _frameGeneration);
            if (_staging.Length < bgra.Length) _staging = new byte[bgra.Length];
            var copyStarted = Stopwatch.GetTimestamp();
            bgra.CopyTo(_staging);
            Interlocked.Add(ref _submitCopyTicks, Stopwatch.GetTimestamp() - copyStarted);
            Interlocked.Increment(ref _submitCopyCount);

            lock (_frameLock)
            {
                // Stop may have run while the copy was in progress. Never publish a
                // frame from an old session into a newly started worker.
                if (!_accepting || generation != Volatile.Read(ref _frameGeneration)) return;
                (_inbox, _staging) = (_staging, _inbox);
                _inWidth = width;
                _inHeight = height;
                if (_hasFrame) Interlocked.Increment(ref _replacedFrames);
                _hasFrame = true; // overwrite an unconsumed frame: latest-frame-wins
                Interlocked.Increment(ref _submittedFrames);
                Monitor.Pulse(_frameLock);
            }
        }
    }

    // ---- Internal ----

    private VirtualCameraStatus Publish(VirtualCameraStatus status)
    {
        if (Equals(Volatile.Read(ref _status), status)) return status;
        Volatile.Write(ref _status, status);
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { _logger.LogError(ex, "Pelanggan StatusChanged melempar exception."); }
        return status;
    }

    /// <summary>Menghentikan thread dan menutup memori bersama. Hanya dipanggil dengan gate dipegang.</summary>
    private void TearDown()
    {
        _accepting = false;
        _workerStop = true;
        // Invalidate any producer that started copying before Stop/TearDown.
        Interlocked.Increment(ref _frameGeneration);
        lock (_frameLock)
        {
            _hasFrame = false;
            Monitor.PulseAll(_frameLock);
        }
        var worker = _worker;
        if (worker is not null)
        {
            // Writer menunjuk ke memori unmanaged yang dipakai worker. Jangan pernah
            // membebaskannya saat thread masih hidup: itu dapat menjadi use-after-unmap.
            // Worker hanya menunggu Monitor atau memproses satu frame lokal, sehingga
            // sinyal stop + pulse di atas harus membuat Join selesai.
            worker.Join();
        }
        _worker = null;
        _writer?.Dispose();   // menandai tidak aktif setelah worker benar-benar berhenti
        _writer = null;
        _options = null;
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

    private void Run(FrameComposer composer, SharedFrameWriter writer)
    {
        // MMCSS gives this time-sensitive worker a multimedia scheduling profile without using
        // an unbounded real-time priority. Registration is released on every worker exit path.
        using var mmcss = MmcssRegistration.TryCreate(_logger);
        var lastBeat = Environment.TickCount64;
        var reportAt = Stopwatch.GetTimestamp();
        var submittedAtReport = Interlocked.Read(ref _submittedFrames);
        var writtenAtReport = Interlocked.Read(ref _writtenFrames);
        long windowWorkerMax = 0, windowComposeMax = 0, windowWriteMax = 0;
        long windowWorkerOver3Ms = 0, windowComposeOver3Ms = 0, windowWriteOver3Ms = 0;
        var over3MsTicks = Stopwatch.Frequency * 3 / 1000;
        while (true)
        {
            int width, height;
            lock (_frameLock)
            {
                while (!_hasFrame && !_workerStop)
                {
                    Monitor.Wait(_frameLock, HeartbeatInterval);
                    if (!_hasFrame && !_workerStop && Environment.TickCount64 - lastBeat >= HeartbeatInterval.TotalMilliseconds) break;
                }
                if (_workerStop) return;
                if (!_hasFrame)
                {
                    width = 0;
                    height = 0;
                }
                else
                {
                    (_inbox, _work) = (_work, _inbox);
                    width = _inWidth;
                    height = _inHeight;
                    _hasFrame = false;
                }
            }

            var writerStarted = Stopwatch.GetTimestamp();
            try
            {
                if (width > 0)
                {
                    var rotation = _rotation;
                    var mirror = _mirror;
                    if (rotation == 0 && !mirror && width == composer.Width && height == composer.Height)
                    {
                        // Ukuran sama, tanpa rotasi/cermin: tulis langsung dari buffer kerja ke memori bersama (satu salinan, bukan dua).
                        var writeStarted = Stopwatch.GetTimestamp();
                        writer.Write(_work.AsSpan(0, width * height * 4), width, height);
                        var writeTicks = Stopwatch.GetTimestamp() - writeStarted;
                        Interlocked.Add(ref _sharedWriteTicks, writeTicks);
                        Interlocked.Increment(ref _sharedWriteCount);
                        UpdateMax(ref _sharedWriteMaxTicks, writeTicks);
                        windowWriteMax = Math.Max(windowWriteMax, writeTicks);
                        if (writeTicks > over3MsTicks) windowWriteOver3Ms++;
                        Interlocked.Increment(ref _writtenFrames);
                    }
                    else
                    {
                        var composeStarted = Stopwatch.GetTimestamp();
                        composer.Compose(_work.AsSpan(0, width * height * 4), width, height, rotation, mirror);
                        var composeTicks = Stopwatch.GetTimestamp() - composeStarted;
                        Interlocked.Add(ref _composeTicks, composeTicks);
                        Interlocked.Increment(ref _composeCount);
                        UpdateMax(ref _composeMaxTicks, composeTicks);
                        windowComposeMax = Math.Max(windowComposeMax, composeTicks);
                        if (composeTicks > over3MsTicks) windowComposeOver3Ms++;

                        var writeStarted = Stopwatch.GetTimestamp();
                        writer.Write(composer.Canvas, composer.Width, composer.Height);
                        var writeTicks = Stopwatch.GetTimestamp() - writeStarted;
                        Interlocked.Add(ref _sharedWriteTicks, writeTicks);
                        Interlocked.Increment(ref _sharedWriteCount);
                        UpdateMax(ref _sharedWriteMaxTicks, writeTicks);
                        windowWriteMax = Math.Max(windowWriteMax, writeTicks);
                        if (writeTicks > over3MsTicks) windowWriteOver3Ms++;
                        Interlocked.Increment(ref _writtenFrames);
                    }
                }
                else
                {
                    writer.Heartbeat();
                }
                lastBeat = Environment.TickCount64;
                var writerElapsed = Stopwatch.GetTimestamp() - writerStarted;
                Interlocked.Add(ref _writerTicks, writerElapsed);
                Interlocked.Increment(ref _writerCount);
                UpdateMax(ref _writerMaxTicks, writerElapsed);
                windowWorkerMax = Math.Max(windowWorkerMax, writerElapsed);
                if (writerElapsed > over3MsTicks) windowWorkerOver3Ms++;
                var now = Stopwatch.GetTimestamp();
                var elapsed = (now - reportAt) / (double)Stopwatch.Frequency;
                if (elapsed >= 5.0)
                {
                    var submitted = Interlocked.Read(ref _submittedFrames);
                    var written = Interlocked.Read(ref _writtenFrames);
                    var replaced = Interlocked.Read(ref _replacedFrames);
                    var copyCount = Interlocked.Read(ref _submitCopyCount);
                    var writerCount = Interlocked.Read(ref _writerCount);
                    var composeCount = Interlocked.Read(ref _composeCount);
                    var sharedWriteCount = Interlocked.Read(ref _sharedWriteCount);
                    var copyAvg = copyCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _submitCopyTicks)) / copyCount;
                    var writerAvg = writerCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _writerTicks)) / writerCount;
                    var composeAvg = composeCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _composeTicks)) / composeCount;
                    var sharedWriteAvg = sharedWriteCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _sharedWriteTicks)) / sharedWriteCount;
                    var submitWaitCount = Interlocked.Read(ref _submitLockWaitCount);
                    var submitWaitAvg = submitWaitCount == 0 ? 0 : TicksToMs(Interlocked.Read(ref _submitLockWaitTicks)) / submitWaitCount;
                    var pending = Metrics.PendingFrames;
                    _logger.LogInformation("Virtual camera pipeline: Submit {InputFps:F1} FPS, writer {WriterFps:F1} FPS, submitted={Submitted}, written={Written}, replaced={Replaced}, pending={Pending}, Submit lock wait avg/max={WaitAvgMs:F3}/{WaitMaxMs:F3} ms, copy avg={CopyMs:F2} ms, shared write avg/max lifetime/window={SharedWriteAvgMs:F2}/{SharedWriteMaxMs:F2}/{SharedWriteWindowMaxMs:F2} ms, compose avg/max lifetime/window={ComposeAvgMs:F2}/{ComposeMaxMs:F2}/{ComposeWindowMaxMs:F2} ms, worker avg/max lifetime/window={WriterAvgMs:F2}/{WriterMaxMs:F2}/{WriterWindowMaxMs:F2} ms, over3ms window write/compose/worker={WriteOver3Ms}/{ComposeOver3Ms}/{WorkerOver3Ms}.",
                        (submitted - submittedAtReport) / elapsed, (written - writtenAtReport) / elapsed, submitted, written, replaced,
                        pending, submitWaitAvg, TicksToMs(Interlocked.Read(ref _submitLockWaitMaxTicks)),
                        copyAvg, sharedWriteAvg, TicksToMs(Interlocked.Read(ref _sharedWriteMaxTicks)), TicksToMs(windowWriteMax),
                        composeAvg, TicksToMs(Interlocked.Read(ref _composeMaxTicks)), TicksToMs(windowComposeMax),
                        writerAvg, TicksToMs(Interlocked.Read(ref _writerMaxTicks)), TicksToMs(windowWorkerMax),
                        windowWriteOver3Ms, windowComposeOver3Ms, windowWorkerOver3Ms);
                    submittedAtReport = submitted;
                    writtenAtReport = written;
                    reportAt = now;
                    windowWorkerMax = windowComposeMax = windowWriteMax = 0;
                    windowWorkerOver3Ms = windowComposeOver3Ms = windowWriteOver3Ms = 0;
                }
            }
            catch (Exception ex)
            {
                // Satu frame gagal tidak boleh mematikan kamera virtual, tetapi kegagalan tetap dihitung dan dicatat.
                Interlocked.Increment(ref _writerFailures);
                _logger.LogWarning(ex, "Frame kamera virtual gagal diproses.");
            }
        }
    }
}
