using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using IDCam.Core.Settings;
using IDCam.Streaming.Control;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Diagnostics;
using IDCam.Streaming.Device;
using IDCam.Streaming.H264;
using Microsoft.Extensions.Logging;

namespace IDCam.Streaming;

public enum StreamState
{
    Idle, Starting, Streaming, Stopping, Failed,
    /// <summary>Kamera depan/belakang sedang diganti pada sesi yang berjalan. Bagi pengguna kamera tetap menyala.</summary>
    Switching
}

/// <summary>Status sesi. <see cref="Message"/> aman ditampilkan ke pengguna. Record: dua status yang sama dianggap sama.</summary>
public sealed record StreamStatus(StreamState State, string Message = "", VideoDimensions? Source = null, VideoDimensions? Output = null)
{
    public static readonly StreamStatus Idle = new(StreamState.Idle);
    public bool AspectFallback { get; init; }
    public VideoDimensions? DisplaySize { get; init; }
    public bool DisplaySizeEstimated { get; init; }

    /// <summary>Kamera dianggap menyala dari sisi UI: sedang streaming, atau sedang berganti kamera.</summary>
    public bool IsCameraOn => State is StreamState.Streaming or StreamState.Switching;
}

public interface ICameraStreamer : IAsyncDisposable
{
    StreamStatus Status { get; }

    /// <summary>Dipicu pada thread latar belakang setiap status berubah.</summary>
    event EventHandler<StreamStatus>? StatusChanged;

    /// <summary>Dipicu pada thread decoder untuk setiap gambar. Lihat <see cref="FrameHandler"/> untuk aturan buffer.</summary>
    event FrameHandler? FrameReady;

    /// <summary>
    /// Menyalakan kamera ponsel. Selesai HANYA setelah gambar pertama benar-benar ter-decode (status Streaming);
    /// bila gagal, melempar <see cref="StreamingException"/> dengan pesan yang aman ditampilkan. Memanggil lagi = restart.
    /// </summary>
    Task StartAsync(CameraStreamRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Mengganti kamera depan/belakang pada sesi yang sedang berjalan. scrcpy hanya membaca camera_facing saat server dimulai,
    /// jadi ini restart sesi internal dengan resolusi dan fps sesi aktif; status tetap menyala (Switching) selama transisi.
    /// Tidak melakukan apa pun bila tidak ada sesi aktif atau kamera sudah sama. Permintaan beruntun dijalankan berurutan dan
    /// yang usang dilewati (yang terbaru menang). Gagal membuka kamera tujuan: sesi berakhir (Failed) dan melempar <see cref="StreamingException"/>.
    /// </summary>
    Task SwitchCameraAsync(CameraFacing camera, CancellationToken cancellationToken = default);

    /// <summary>Menghentikan sesi dan membersihkan ponsel (server, forward). Aman dipanggil berulang.</summary>
    Task StopAsync();

    /// <summary>
    /// Dipicu pada thread latar SETELAH decoder sesi yang berakhir dibuang (stop, ganti kamera, restart, putus, atau percobaan start yang gagal), sehingga
    /// tidak ada lagi gambar dari sesi itu yang akan datang. Penerima membuang gambar yang masih tertahan di antreannya (mis. <c>FramePipeline.Reset</c>),
    /// agar gambar lama tidak muncul di sesi berikutnya.
    /// </summary>
    event EventHandler? SessionClosed;

    /// <summary>Keadaan kontrol kamera (senter, zoom bawaan) yang sudah dikonfirmasi ponsel. <see cref="CameraControlState.None"/> bila tidak ada sesi.</summary>
    CameraControlState Control { get; }

    /// <summary>Dipicu pada thread latar setiap <see cref="Control"/> berubah. Senter selalu kembali mati dan zoom kembali 1,0x saat sesi berakhir atau kamera diganti.</summary>
    event EventHandler<CameraControlState>? ControlChanged;

    /// <summary>
    /// Menyalakan/mematikan senter kamera yang sedang dipakai lewat control channel sesi yang sama. Selesai HANYA setelah ponsel mengonfirmasi;
    /// bila sesi belum siap, kamera tidak mendukung senter, atau ponsel tidak mengonfirmasi, melempar <see cref="StreamingException"/>.
    /// </summary>
    Task SetTorchAsync(bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Mengarahkan zoom bawaan kamera ke tingkat terdekat dengan <paramref name="ratio"/> (langkah 1/16). Tidak membuat sesi baru dan tidak mengubah resolusi.
    /// Mengembalikan rasio aktual yang dikonfirmasi ponsel. Melempar <see cref="StreamingException"/> bila zoom bawaan tidak tersedia.
    /// </summary>
    Task<double> SetNativeZoomAsync(double ratio, CancellationToken cancellationToken = default);
}

public sealed class CameraStreamer : ICameraStreamer
{
    private static readonly TimeSpan FirstBytesTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(8);
    private const int MaxHeaderBytes = 256 * 1024;
    private const int ReadBufferSize = 64 * 1024;
    private static readonly TimeSpan DiagnosticsInterval = TimeSpan.FromSeconds(5);

    private readonly IStreamAdb _adb;
    private readonly IScrcpyServerFile _serverFile;
    private readonly IVideoDecoderFactory _decoders;
    private readonly ILogger<CameraStreamer> _logger;
    private readonly ICameraProbe? _probe;
    private CameraControlState _controlState = CameraControlState.None;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Session? _active;
    private StreamStatus _status = StreamStatus.Idle;
    private int _requestTicket;   // naik pada setiap Start/Stop/Switch; Switch dengan tiket usang dilewati

    public CameraStreamer(IStreamAdb adb, IScrcpyServerFile serverFile, IVideoDecoderFactory decoders, ILogger<CameraStreamer> logger, ICameraProbe? probe = null)
    {
        _probe = probe;
        _adb = adb;
        _serverFile = serverFile;
        _decoders = decoders;
        _logger = logger;
    }

    public StreamStatus Status => Volatile.Read(ref _status);

    public event EventHandler<StreamStatus>? StatusChanged;
    public event FrameHandler? FrameReady;
    public event EventHandler<CameraControlState>? ControlChanged;
    public event EventHandler? SessionClosed;

    public CameraControlState Control => Volatile.Read(ref _controlState);

    // ------------------------------------------------------------------ Start / Stop

    public async Task StartAsync(CameraStreamRequest request, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _requestTicket);   // membuat Switch yang masih antre menjadi usang
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await TearDownActiveAsync(announce: true).ConfigureAwait(false);
            Publish(new StreamStatus(StreamState.Starting, "Menyalakan kamera…"));
            await RunStartAsync(request, switching: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SwitchCameraAsync(CameraFacing camera, CancellationToken cancellationToken = default)
    {
        var ticket = Interlocked.Increment(ref _requestTicket);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (ticket != Volatile.Read(ref _requestTicket)) return;                 // digantikan permintaan yang lebih baru
            if (_active?.Request is not { } current || current.Camera == camera) return;   // tidak ada sesi aktif, atau sudah kamera itu

            _logger.LogInformation("Mengganti kamera {From} -> {To} (restart sesi internal).", current.Camera, camera);
            Publish(new StreamStatus(StreamState.Switching, "Mengganti kamera…"));
            await TearDownActiveAsync(announce: false).ConfigureAwait(false);
            await RunStartAsync(current with { Camera = camera }, switching: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Menjalankan sesi baru (gate sudah dipegang, sesi lama sudah dibuang). Mengatur status akhir: Streaming, Idle (batal), atau Failed.</summary>
    private async Task RunStartAsync(CameraStreamRequest request, bool switching, CancellationToken cancellationToken)
    {
        var progress = switching ? StreamState.Switching : StreamState.Starting;
        try
        {
            _decoders.EnsureAvailable();
            var displaySizeEstimated = false;
            if (request.Aspect == PreviewAspect.Native)
            {
                VideoDimensions? display = null;
                try { display = await _adb.GetDisplaySizeAsync(request.Serial, cancellationToken).ConfigureAwait(false); }
                catch (StreamingException ex) { _logger.LogWarning(ex, "Ukuran layar ponsel tidak dapat dibaca."); }
                displaySizeEstimated = display is null;
                request = request with { DisplaySize = display ?? new VideoDimensions(2400, 1080) };
            }
            var ladder = ScrcpyServerArguments.FallbackLadder(request.Resolution);
            StreamingException? last = null;

            for (var i = 0; i < ladder.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attempt = request with { Resolution = ladder[i] };
                try
                {
                    Session session;
                    var aspectFallback = false;
                    try
                    {
                        session = await RunAttemptAsync(attempt, cancellationToken).ConfigureAwait(false);
                    }
                    catch (StreamingException ex) when (ex.Kind == StreamFailure.Unsupported && request.Aspect == PreviewAspect.Native)
                    {
                        _logger.LogWarning("Rasio layar tidak tersedia pada kamera. Memakai tangkapan sensor untuk keluaran FULL.");
                        try
                        {
                            session = await RunAttemptAsync(attempt with { DisplaySize = null }, cancellationToken).ConfigureAwait(false);
                        }
                        catch (StreamingException sensorError) when (sensorError.Kind == StreamFailure.Unsupported)
                        {
                            session = await RunAttemptAsync(attempt with { Aspect = PreviewAspect.Ratio16x9, DisplaySize = null }, cancellationToken).ConfigureAwait(false);
                        }
                        aspectFallback = true;
                    }
                    catch (StreamingException ex) when (ex.Kind == StreamFailure.Unsupported
                        && request.AllowAspectCropFallback && request.Aspect != PreviewAspect.Native)
                    {
                        _logger.LogWarning("Rasio {Aspect} tidak tersedia; memakai tangkapan sensor dengan crop keluaran.", request.Aspect);
                        session = await RunAttemptAsync(attempt with { Aspect = PreviewAspect.Native, DisplaySize = null }, cancellationToken).ConfigureAwait(false);
                        aspectFallback = true;
                    }
                    session.Request = request;   // permintaan asli (bukan hasil fallback resolusi), dasar untuk pergantian kamera berikutnya
                    Publish(new StreamStatus(StreamState.Streaming, string.Empty, session.Source, session.Output)
                    {
                        AspectFallback = aspectFallback,
                        DisplaySize = request.DisplaySize,
                        DisplaySizeEstimated = displaySizeEstimated
                    });
                    return;
                }
                catch (StreamingException ex) when (IsRetryable(ex.Kind) && i < ladder.Count - 1)
                {
                    last = ex;
                    _logger.LogWarning("Percobaan {Resolution} gagal ({Kind}); mencoba resolusi lebih rendah.", ladder[i], ex.Kind);
                    Publish(new StreamStatus(progress, switching ? "Mengganti kamera… mencoba resolusi lebih rendah…" : "Resolusi ini tidak didukung kamera; mencoba yang lebih rendah…"));
                }
            }

            throw last ?? new StreamingException(StreamFailure.Internal, "Kamera tidak dapat dinyalakan.");
        }
        catch (OperationCanceledException)
        {
            Publish(StreamStatus.Idle);
            throw;
        }
        catch (StreamingException ex)
        {
            _logger.LogWarning("Streaming gagal dimulai: {Kind}.", ex.Kind);
            if (!switching)
            {
                Publish(new StreamStatus(StreamState.Failed, ex.Message));
                throw;
            }
            var label = request.Camera == CameraFacing.Front ? "depan" : "belakang";
            var shown = new StreamingException(ex.Kind, $"Kamera {label} tidak dapat dibuka. {ex.Message}", ex);
            Publish(new StreamStatus(StreamState.Failed, shown.Message));
            throw shown;
        }
    }

    public async Task StopAsync()
    {
        Interlocked.Increment(ref _requestTicket);   // Switch yang masih antre tidak boleh menyalakan kamera lagi setelah Stop
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_active is null && Status.State is StreamState.Idle) return;
            await TearDownActiveAsync(announce: true).ConfigureAwait(false);
            Publish(StreamStatus.Idle);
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

    private async Task TearDownActiveAsync(bool announce)
    {
        var session = Interlocked.Exchange(ref _active, null);
        if (session is null) return;
        // Senter dimatikan lebih dulu (upaya terbaik); status kontrol kembali ke awal (senter mati, zoom 1,0x) sebelum sesi ditutup.
        if (session.Control is { } control) await control.TryTorchOffAsync().ConfigureAwait(false);
        SetControl(CameraControlState.None);
        if (announce) Publish(new StreamStatus(StreamState.Stopping, "Menghentikan kamera…"));
        await session.DisposeAsync().ConfigureAwait(false);
        RaiseSessionClosed();
    }

    private void RaiseSessionClosed()
    {
        try { SessionClosed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { _logger.LogError(ex, "Pelanggan SessionClosed melempar exception."); }
    }

    private static bool IsRetryable(StreamFailure kind) => kind is StreamFailure.ServerExited or StreamFailure.NoVideo or StreamFailure.NoFrames;

    // ------------------------------------------------------------------ Satu percobaan

    private async Task<Session> RunAttemptAsync(CameraStreamRequest request, CancellationToken ct)
    {
        var serverPath = await _serverFile.ResolveVerifiedAsync(ct).ConfigureAwait(false);

        var scid = ScrcpyServerArguments.NewScid();
        var args = ScrcpyServerArguments.Build(request, scid);

        var session = new Session(request.Serial, _adb, _logger);
        try
        {
            await _adb.PushServerAsync(request.Serial, serverPath, ct).ConfigureAwait(false);
            session.ServerFilePushed = true;

            session.Port = await _adb.ForwardAsync(request.Serial, ScrcpyServerArguments.SocketName(scid), ct).ConfigureAwait(false);
            session.Server = _adb.StartServer(request.Serial, args);

            var (client, controlClient, first) = await ConnectAsync(session.Port, session.Server, ct).ConfigureAwait(false);
            session.Client = client;
            session.ControlClient = controlClient;
            var stream = client.GetStream();

            // Kumpulkan byte awal sampai SPS lengkap terbaca: dari situ ukuran gambar diketahui sebelum decoder dijalankan.
            var header = new List<byte>(first);
            var dims = await ReadUntilSpsAsync(stream, header, session.Server, ct).ConfigureAwait(false);
            session.Source = dims;

            var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Decoder = _decoders.Create(dims, request.PreviewMaxWidth, (bgra, w, h) =>
            {
                if (session.IsDisposed) return;   // gambar yang terlambat dari sesi lama tidak boleh sampai ke preview
                session.Metrics.OnFrameDecoded();
                firstFrame.TrySetResult();
                var callbackStarted = Stopwatch.GetTimestamp();
                FrameReady?.Invoke(bgra, w, h);
                session.Metrics.OnFrameProcessed(0, Stopwatch.GetTimestamp() - callbackStarted);
                // Laporan 5 detik untuk mengukur serah-terima downstream; log dipindah ke thread pool agar jalur decode tidak menunggu sink.
                if (_logger.IsEnabled(LogLevel.Information)
                    && Interlocked.CompareExchange(ref session.MetricsLogQueued, 1, 0) == 0)
                {
                    if (session.Metrics.TakeReportIfDue(DiagnosticsInterval, out var report))
                    {
                        var backlog = report.BacklogSuspected(session.Request?.FrameRate ?? 30);
                        if (!ThreadPool.QueueUserWorkItem(static state =>
                        {
                            var item = ((ILogger<CameraStreamer> Logger, StreamMetricsReport Report, bool Backlog, Session Session))state!;
                            try
                            {
                                item.Logger.LogInformation("Streaming per tahap: decode {DecodeFps:F1} FPS, callback downstream {CallbackFps:F1} FPS, socket read max {SocketReadMaxMs:F1} ms, decoder write avg/max {DecoderWriteAvgMs:F2}/{DecoderWriteMaxMs:F1} ms, callback avg/max {CallbackAvgMs:F2}/{CallbackMaxMs:F2} ms, decoder lag {DecoderLagFrames} frame ({DecoderLagChange:+0;-0;0}){Backlog}",
                                    item.Report.DecodedFps, item.Report.DeliveredFps, item.Report.SocketReadMaxMs,
                                    item.Report.DecoderWriteAvgMs, item.Report.DecoderWriteMaxMs, item.Report.DeliverAvgMs,
                                    item.Report.DeliverMaxMs, item.Report.DecoderLagFrames, item.Report.DecoderLagChange,
                                    item.Backlog ? " [indikasi backlog]" : string.Empty);
                            }
                            finally { Volatile.Write(ref item.Session.MetricsLogQueued, 0); }
                        }, (_logger, report, backlog, session)))
                            Volatile.Write(ref session.MetricsLogQueued, 0);
                    }
                    else Volatile.Write(ref session.MetricsLogQueued, 0);
                }
            });
            session.Output = session.Decoder.OutputSize;

            var headerBytes = header.ToArray();
            session.Counter.Feed(headerBytes);
            session.Metrics.SetSlicesFed(session.Counter.IdrFrames + session.Counter.NonIdrFrames);
            await session.Decoder.WriteAsync(headerBytes, ct).ConfigureAwait(false);

            session.Pump = Task.Run(() => PumpAsync(session, stream));
            _ = WatchServerAsync(session);

            // Status "Streaming" hanya setelah gambar pertama benar-benar ter-decode.
            using var frameWait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var winner = await Task.WhenAny(firstFrame.Task, session.Decoder.Completed, session.Pump, Task.Delay(FirstFrameTimeout, frameWait.Token)).ConfigureAwait(false);
            frameWait.Cancel();
            ct.ThrowIfCancellationRequested();
            if (!firstFrame.Task.IsCompleted)
            {
                if (session.Server.Exited.IsCompleted) throw ServerExited(session.Server);
                var errors = string.Join(" | ", session.Decoder.RecentErrors);
                _logger.LogWarning("Tidak ada gambar ter-decode ({Reason}). Keluaran decoder: {Errors}",
                    winner == session.Decoder.Completed ? "decoder berhenti" : "waktu habis", errors);
                throw new StreamingException(StreamFailure.NoFrames,
                    "Video diterima dari ponsel tetapi tidak dapat di-decode. Coba resolusi lebih rendah, atau nyalakan ulang kamera.");
            }

            // Sesi resmi berjalan. Bila pump atau server sempat mati sebelum ini, EndSessionAsync mengabaikannya (belum Established): tangani di sini.
            _active = session;
            session.Established = true;
            session.Control = new CameraControl(session.ControlClient!.GetStream(), session.Server, _logger, OnControlChanged);
            if (session.Pump.IsCompleted || session.Server.Exited.IsCompleted)
                throw new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus. Periksa kabel atau jaringan, lalu nyalakan kamera lagi.");

            _ = ProbeCapabilitiesAsync(session, request);
            _logger.LogInformation("Streaming aktif: sumber {SourceW}x{SourceH}, preview {OutW}x{OutH}.", dims.Width, dims.Height, session.Output.Value.Width, session.Output.Value.Height);
            return session;
        }
        catch
        {
            Interlocked.CompareExchange(ref _active, null, session);
            await session.DisposeAsync().ConfigureAwait(false);
            RaiseSessionClosed();   // percobaan gagal mungkin sempat menghasilkan gambar; jangan sampai tampil
            throw;
        }
    }

    /// <summary>
    /// Tersambung ke soket lokal hasil <c>adb forward</c> dalam urutan yang dipakai server scrcpy: soket video dulu, tunggu 1 byte konfirmasi
    /// (send_dummy_byte) yang membuktikan server sudah menerimanya, baru soket kontrol. EOF sebelum byte konfirmasi berarti server belum
    /// mendengarkan: ulangi sampai batas waktu. Server baru mengirim video setelah kedua soket diterima.
    /// </summary>
    private static async Task<(TcpClient Video, TcpClient Control, byte[] First)> ConnectAsync(int port, IRunningProcess server, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (server.Exited.IsCompleted) throw ServerExited(server);
            var remaining = FirstBytesTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new StreamingException(StreamFailure.NoVideo, "Ponsel tidak mengirim video. Pastikan layar ponsel menyala dan tidak ada aplikasi lain yang memakai kamera.");

            var video = new TcpClient { NoDelay = true };
            TcpClient? control = null;
            var keep = false;
            byte[]? afterDummy = null;
            try
            {
                await ConnectLoopbackAsync(video, port, ct).ConfigureAwait(false);

                var buffer = new byte[ReadBufferSize];
                var read = video.GetStream().ReadAsync(buffer, ct).AsTask();
                ObserveFault(read);
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var done = await Task.WhenAny(read, server.Exited, Task.Delay(remaining, waitCts.Token)).ConfigureAwait(false);
                waitCts.Cancel();

                if (done == read)
                {
                    var n = await read.ConfigureAwait(false);
                    if (n > 0)
                    {
                        afterDummy = buffer.AsSpan(1, n - 1).ToArray();   // byte pertama adalah konfirmasi, sisanya (bila ada) sudah video
                        keep = true;
                    }
                    // n == 0: EOF, server belum siap. Coba lagi.
                }
                else if (done == server.Exited)
                {
                    throw ServerExited(server);
                }
                // else: waktu habis; loop berikutnya melempar NoVideo.
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is (SocketException or IOException or ObjectDisposedException or OperationCanceledException))
            {
                // belum tersambung atau diputus adb; ulangi
            }
            finally
            {
                if (!keep) video.Dispose();
            }

            if (keep)
            {
                // Server sudah menerima soket video dan menunggu soket kontrol. Kegagalan di sini bukan "belum siap": jangan mengulang.
                try
                {
                    control = new TcpClient { NoDelay = true };
                    await ConnectLoopbackAsync(control, port, ct).ConfigureAwait(false);
                    var first = afterDummy!;
                    if (first.Length == 0) first = await ReadFirstVideoBytesAsync(video, server, FirstBytesTimeout - clock.Elapsed, ct).ConfigureAwait(false);
                    return (video, control, first);
                }
                catch (Exception ex) when (ex is (SocketException or IOException or ObjectDisposedException))
                {
                    video.Dispose();
                    control?.Dispose();
                    throw new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus saat memulai video.", ex);
                }
                catch
                {
                    video.Dispose();
                    control?.Dispose();
                    throw;
                }
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }
    }

    private static async Task ConnectLoopbackAsync(TcpClient client, int port, CancellationToken ct)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(TimeSpan.FromSeconds(2));
        await client.ConnectAsync(IPAddress.Loopback, port, connectCts.Token).ConfigureAwait(false);
    }

    /// <summary>Menunggu byte video pertama setelah kedua soket tersambung (kamera ponsel butuh beberapa saat untuk mulai).</summary>
    private static async Task<byte[]> ReadFirstVideoBytesAsync(TcpClient video, IRunningProcess server, TimeSpan remaining, CancellationToken ct)
    {
        if (remaining <= TimeSpan.Zero)
            throw new StreamingException(StreamFailure.NoVideo, "Ponsel tidak mengirim video. Pastikan layar ponsel menyala dan tidak ada aplikasi lain yang memakai kamera.");
        var buffer = new byte[ReadBufferSize];
        var read = video.GetStream().ReadAsync(buffer, ct).AsTask();
        ObserveFault(read);
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var done = await Task.WhenAny(read, server.Exited, Task.Delay(remaining, waitCts.Token)).ConfigureAwait(false);
        waitCts.Cancel();
        ct.ThrowIfCancellationRequested();

        if (done == server.Exited && !read.IsCompleted) throw ServerExited(server);
        if (done != read)
            throw new StreamingException(StreamFailure.NoVideo, "Ponsel tidak mengirim video. Pastikan layar ponsel menyala dan tidak ada aplikasi lain yang memakai kamera.");
        var n = await read.ConfigureAwait(false);
        if (n == 0) throw new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus saat memulai video.");
        return buffer.AsSpan(0, n).ToArray();
    }

    private static async Task<VideoDimensions> ReadUntilSpsAsync(NetworkStream stream, List<byte> header, IRunningProcess server, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HeaderTimeout);
        var buffer = new byte[ReadBufferSize];

        while (true)
        {
            if (SpsParser.TryFindDimensions(header.ToArray(), out var dims)) return dims;
            if (header.Count > MaxHeaderBytes)
                throw new StreamingException(StreamFailure.NoFrames, "Aliran video dari ponsel tidak dikenali (SPS tidak ditemukan).");
            if (server.Exited.IsCompleted) throw ServerExited(server);

            int n;
            try
            {
                n = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new StreamingException(StreamFailure.NoVideo, "Ponsel mengirim data tetapi bukan video H.264 yang valid.");
            }
            catch (IOException ex)
            {
                throw new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus saat memulai video.", ex);
            }
            if (n == 0) throw new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus saat memulai video.");
            header.AddRange(buffer.AsSpan(0, n).ToArray());
        }
    }

    // ------------------------------------------------------------------ Selama streaming

    private async Task PumpAsync(Session session, NetworkStream stream)
    {
        var buffer = new byte[ReadBufferSize];
        try
        {
            while (true)
            {
                var readStart = Stopwatch.GetTimestamp();
                var n = await stream.ReadAsync(buffer, session.Cancellation.Token).ConfigureAwait(false);
                if (n == 0) break;
                var writeStart = Stopwatch.GetTimestamp();
                session.Metrics.OnBytesRead(n, writeStart - readStart);
                session.Counter.Feed(buffer.AsSpan(0, n));
                session.Metrics.SetSlicesFed(session.Counter.IdrFrames + session.Counter.NonIdrFrames);
                await session.Decoder!.WriteAsync(buffer.AsMemory(0, n), session.Cancellation.Token).ConfigureAwait(false);
                // Waktu menulis ke decoder yang panjang berarti decoder tidak mengejar data yang masuk: data menumpuk di pipe dan soket (backlog).
                session.Metrics.OnDecoderWrite(Stopwatch.GetTimestamp() - writeStart);
            }
            await EndSessionAsync(session, new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus. Periksa kabel atau jaringan, lalu nyalakan kamera lagi.")).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* dihentikan oleh pengguna */ }
        catch (StreamingException ex) { await EndSessionAsync(session, ex).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            if (!session.Cancellation.IsCancellationRequested)
                await EndSessionAsync(session, new StreamingException(StreamFailure.ConnectionLost, "Koneksi ke ponsel terputus. Periksa kabel atau jaringan, lalu nyalakan kamera lagi.", ex)).ConfigureAwait(false);
        }
    }

    private async Task WatchServerAsync(Session session)
    {
        try
        {
            await session.Server!.Exited.ConfigureAwait(false);
            if (!session.Cancellation.IsCancellationRequested)
                await EndSessionAsync(session, ServerExited(session.Server)).ConfigureAwait(false);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "WatchServerAsync berhenti."); }
    }

    /// <summary>Sesi berakhir bukan karena permintaan pengguna. Hanya satu pemanggil yang menang; sisanya diam.</summary>
    private async Task EndSessionAsync(Session session, StreamingException reason)
    {
        if (!session.Established) return;   // masih dalam percobaan start: pemanggil StartAsync yang menangani
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _active, null, session), session)) return;

        _logger.LogWarning("Sesi streaming berakhir: {Kind}.", reason.Kind);
        SetControl(CameraControlState.None);   // koneksi putus: senter ikut mati bersama kamera, zoom kembali 1,0x
        Publish(new StreamStatus(StreamState.Failed, reason.Message));

        // Dibuang di luar konteks pemanggil: pemanggil bisa saja pump itu sendiri, dan DisposeAsync menunggu pump selesai.
        _ = Task.Run(async () =>
        {
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogError(ex, "Gagal membersihkan sesi yang berakhir."); }
            RaiseSessionClosed();
        });
        await Task.CompletedTask.ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ Kontrol kamera

    public Task SetTorchAsync(bool enabled, CancellationToken cancellationToken = default)
        => ActiveControl().SetTorchAsync(enabled, cancellationToken);

    public Task<double> SetNativeZoomAsync(double ratio, CancellationToken cancellationToken = default)
        => ActiveControl().SetNativeZoomAsync(ratio, cancellationToken);

    private CameraControl ActiveControl()
        => Volatile.Read(ref _active)?.Control
           ?? throw new StreamingException(StreamFailure.ControlUnavailable, "Kamera belum siap. Nyalakan kamera lebih dulu.");

    private void OnControlChanged(CameraControl source, CameraControlState state)
    {
        // Hanya kontrol milik sesi aktif yang boleh memengaruhi status; sesi lama yang terlambat diabaikan.
        if (!ReferenceEquals(Volatile.Read(ref _active)?.Control, source)) return;
        SetControl(state);
    }

    private void SetControl(CameraControlState state)
    {
        if (Equals(Volatile.Read(ref _controlState), state)) return;
        Volatile.Write(ref _controlState, state);
        try { ControlChanged?.Invoke(this, state); }
        catch (Exception ex) { _logger.LogError(ex, "Pelanggan ControlChanged melempar exception."); }
    }

    /// <summary>Memeriksa kemampuan kamera di latar belakang agar tidak menambah waktu start. Gagal = tanpa senter dan zoom bawaan (zoom digital tetap ada).</summary>
    private async Task ProbeCapabilitiesAsync(Session session, CameraStreamRequest request)
    {
        CameraCapabilities capabilities;
        try
        {
            capabilities = _probe is null
                ? CameraCapabilities.Unavailable
                : await _probe.ProbeAsync(request.Serial, request.Camera, session.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kemampuan kamera tidak dapat diperiksa; senter dan zoom bawaan dinonaktifkan.");
            capabilities = CameraCapabilities.Unavailable;
        }
        if (session.IsDisposed) return;
        session.Control?.ApplyCapabilities(capabilities);
    }

    // ------------------------------------------------------------------ Util

    private static StreamingException ServerExited(IRunningProcess server)
    {
        var tail = string.Join("\n", server.RecentOutput);
        string message;
        // Heuristik atas teks keluaran server; pesan pastinya per pabrikan belum diverifikasi di perangkat (Needs Testing).
        if (tail.Contains("Could not select camera size", StringComparison.OrdinalIgnoreCase))
            return new StreamingException(StreamFailure.Unsupported, "Rasio atau ukuran tangkapan tidak tersedia pada kamera ini. Coba FULL atau rasio lain.");
        if (tail.Contains("permission", StringComparison.OrdinalIgnoreCase) || tail.Contains("SecurityException", StringComparison.OrdinalIgnoreCase))
            message = "Ponsel menolak akses kamera dari IDCam. Beberapa pabrikan memblokir akses kamera lewat USB debugging; periksa izin di Opsi pengembang.";
        else if (tail.Contains("in use", StringComparison.OrdinalIgnoreCase) || tail.Contains("CameraAccessException", StringComparison.OrdinalIgnoreCase))
            message = "Kamera sedang dipakai aplikasi lain di ponsel. Tutup aplikasi itu lalu coba lagi.";
        else if (tail.Contains("not supported", StringComparison.OrdinalIgnoreCase))
            message = "Ponsel tidak mendukung pengaturan kamera ini. Coba resolusi atau frame rate yang lebih rendah.";
        else
            message = "Server kamera di ponsel berhenti. Coba nyalakan ulang kamera.";
        return new StreamingException(StreamFailure.ServerExited, message);
    }

    private static void ObserveFault(Task task)
        => _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private void Publish(StreamStatus status)
    {
        if (Equals(Volatile.Read(ref _status), status)) return;
        Volatile.Write(ref _status, status);
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { _logger.LogError(ex, "Pelanggan StatusChanged melempar exception."); }
    }

    // ------------------------------------------------------------------ Sumber daya satu sesi

    private sealed class Session : IAsyncDisposable
    {
        private readonly string _serial;
        private readonly IStreamAdb _adb;
        private readonly ILogger _logger;
        private int _disposed;

        public Session(string serial, IStreamAdb adb, ILogger logger)
        {
            _serial = serial;
            _adb = adb;
            _logger = logger;
        }

        public CancellationTokenSource Cancellation { get; } = new();
        public NalCounter Counter { get; } = new();
        public StreamMetrics Metrics { get; } = new();
        public int MetricsLogQueued;
        public volatile bool Established;
        public bool IsDisposed => Volatile.Read(ref _disposed) == 1;
        /// <summary>Permintaan asli sesi ini; diisi setelah sesi berjalan. Dipakai SwitchCameraAsync agar resolusi dan fps tidak berubah.</summary>
        public CameraStreamRequest? Request { get; set; }
        public bool ServerFilePushed { get; set; }
        public int Port { get; set; }
        public IRunningProcess? Server { get; set; }
        public TcpClient? Client { get; set; }
        public TcpClient? ControlClient { get; set; }
        public CameraControl? Control { get; set; }
        public IVideoDecoder? Decoder { get; set; }
        public Task? Pump { get; set; }
        public VideoDimensions? Source { get; set; }
        public VideoDimensions? Output { get; set; }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

            var summary = Metrics.TakeReport();
            _logger.LogInformation("Sesi ditutup: {Nal} NAL unit, {Idr} IDR, {Frames} gambar ter-decode pada jendela terakhir ({Report}).",
                Counter.TotalNalUnits, Counter.IdrFrames, summary.FramesDecoded, summary);

            Cancellation.Cancel();
            Control?.Dispose();
            try { Client?.Dispose(); } catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            try { ControlClient?.Dispose(); } catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            if (Decoder is not null) await Decoder.DisposeAsync().ConfigureAwait(false);
            if (Server is not null) await Server.DisposeAsync().ConfigureAwait(false);
            if (Pump is not null)
            {
                try { await Pump.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
            }

            // Pembersihan di ponsel: paralel dan upaya terbaik.
            var cleanup = new List<Task>();
            if (Port != 0) cleanup.Add(_adb.RemoveForwardAsync(_serial, Port));
            if (ServerFilePushed) cleanup.Add(_adb.RemoveServerFileAsync(_serial));
            await Task.WhenAll(cleanup).ConfigureAwait(false);
            Cancellation.Dispose();
        }
    }
}
