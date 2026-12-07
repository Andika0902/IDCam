using IDCam.Core.Imaging;
using IDCam.Streaming.Device;
using Microsoft.Extensions.Logging;

namespace IDCam.Streaming.Control;

/// <summary>
/// Kontrol kamera untuk SATU sesi streaming, lewat soket kontrol sesi yang sama (tidak ada sesi kedua). Protokol scrcpy tidak punya balasan
/// untuk perintah kamera, jadi konfirmasi dibaca dari log server: "Turn camera torch on/off" dan "Set camera zoom: x" (nilai aktual setelah dijepit).
/// Status yang dipublikasikan hanya berubah setelah konfirmasi itu diterima.
/// </summary>
internal sealed class CameraControl : IDisposable
{
    private readonly Stream _stream;
    private readonly IRunningProcess _server;
    private readonly ILogger _logger;
    private readonly Action<CameraControl, CameraControlState> _publish;
    private readonly TimeSpan _ackTimeout;
    private readonly TimeSpan _errorGrace;

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _torchGate = new(1, 1);
    private readonly SemaphoreSlim _zoomGate = new(1, 1);
    private readonly SemaphoreSlim _zoomAcks = new(0);
    private readonly object _stateLock = new();
    private CameraControlState _state = CameraControlState.None;
    private int _maxIndex;
    private int _zoomIndex;      // tingkat native yang terakhir dikonfirmasi ponsel
    private int _zoomTarget;     // tingkat yang diminta terbaru
    private TaskCompletionSource<bool>? _torchAck;
    private bool _torchAckOn;
    private int _disposed;

    public CameraControl(Stream stream, IRunningProcess server, ILogger logger, Action<CameraControl, CameraControlState> publish,
        TimeSpan? ackTimeout = null, TimeSpan? errorGrace = null)
    {
        _stream = stream;
        _server = server;
        _logger = logger;
        _publish = publish;
        _ackTimeout = ackTimeout ?? TimeSpan.FromSeconds(2);
        _errorGrace = errorGrace ?? TimeSpan.FromMilliseconds(300);
        _server.LineReceived += OnLine;
    }

    public CameraControlState State { get { lock (_stateLock) return _state; } }

    /// <summary>Dipanggil setelah pemeriksaan kamera selesai: kontrol baru dianggap siap.</summary>
    public void ApplyCapabilities(CameraCapabilities capabilities)
    {
        _maxIndex = ZoomMath.MaxNativeIndex(capabilities.CameraZoomMax);
        Update(s => s with
        {
            Ready = true,
            Torch = capabilities.Torch,
            NativeZoomMax = ZoomMath.NativeMaxReachable(capabilities.CameraZoomMax)
        });
    }

    // ------------------------------------------------------------------ Senter

    public async Task SetTorchAsync(bool on, CancellationToken cancellationToken)
    {
        await _torchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = State;
            if (!state.Ready) throw new StreamingException(StreamFailure.ControlUnavailable, "Kamera belum siap. Nyalakan kamera lebih dulu.");
            if (on && state.Torch != TorchSupport.Supported) throw new StreamingException(StreamFailure.Unsupported, "Kamera ini tidak mendukung senter.");
            if (!on && !state.TorchOn) return;

            var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _torchAckOn = on;
            Volatile.Write(ref _torchAck, ack);
            try
            {
                await SendAsync(CameraControlMessages.SetTorch(on), cancellationToken).ConfigureAwait(false);
                var done = await Task.WhenAny(ack.Task, Task.Delay(_ackTimeout, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (done != ack.Task)
                    throw new StreamingException(StreamFailure.ControlFailed, "Ponsel tidak menanggapi perintah senter.");
                if (!await ack.Task.ConfigureAwait(false))
                    throw new StreamingException(StreamFailure.ControlFailed, "Ponsel menolak perintah senter.");
            }
            finally
            {
                Volatile.Write(ref _torchAck, null);
            }
            Update(s => s with { TorchOn = on });
        }
        finally
        {
            _torchGate.Release();
        }
    }

    /// <summary>Mematikan senter sebelum sesi ditutup. Upaya terbaik: tidak pernah melempar.</summary>
    public async Task TryTorchOffAsync()
    {
        if (!State.TorchOn) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await SendAsync(CameraControlMessages.SetTorch(false), cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or StreamingException)
        {
            _logger.LogDebug(ex, "Senter tidak sempat dimatikan lewat kontrol; menutup sesi akan melepas kamera.");
        }
        Update(s => s with { TorchOn = false });
    }

    // ------------------------------------------------------------------ Zoom bawaan

    /// <summary>
    /// Mengarahkan zoom bawaan kamera ke tingkat terdekat dengan <paramref name="ratio"/>. Permintaan beruntun digabung: yang sedang berjalan
    /// selalu mengejar target terbaru, jadi menggeser slider cepat tidak menumpuk perintah usang. Mengembalikan rasio aktual terkonfirmasi.
    /// </summary>
    public async Task<double> SetNativeZoomAsync(double ratio, CancellationToken cancellationToken)
    {
        var state = State;
        if (!state.Ready) throw new StreamingException(StreamFailure.ControlUnavailable, "Kamera belum siap. Nyalakan kamera lebih dulu.");
        if (!state.NativeZoomAvailable) throw new StreamingException(StreamFailure.Unsupported, "Kamera ini tidak mendukung zoom bawaan.");

        Volatile.Write(ref _zoomTarget, ZoomMath.NativeIndex(ratio, _maxIndex));
        await _zoomGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var want = Volatile.Read(ref _zoomTarget);
                var have = Volatile.Read(ref _zoomIndex);
                if (want == have) break;

                var steps = Math.Min(Math.Abs(want - have), 64);
                while (_zoomAcks.Wait(0)) { /* buang konfirmasi usang */ }
                await SendAsync(CameraControlMessages.Zoom(want > have, steps), cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < steps; i++)
                {
                    if (!await _zoomAcks.WaitAsync(_ackTimeout, cancellationToken).ConfigureAwait(false))
                        throw new StreamingException(StreamFailure.ControlFailed, "Ponsel tidak menanggapi perintah zoom.");
                }
                if (Volatile.Read(ref _zoomIndex) == have) break;   // tidak ada kemajuan (mis. sudah di batas kamera): jangan berputar selamanya
            }
        }
        finally
        {
            _zoomGate.Release();
        }
        return State.NativeZoom;
    }

    // ------------------------------------------------------------------ Dalam

    private async Task SendAsync(byte[] bytes, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new StreamingException(StreamFailure.ControlFailed, "Perintah tidak dapat dikirim ke ponsel.", ex);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void OnLine(string line)
    {
        if (Volatile.Read(ref _disposed) == 1) return;

        if (ServerLogParser.TryParseZoom(line, out var zoom))
        {
            var index = Math.Max(0, (int)Math.Round(Math.Log(zoom) / Math.Log(ZoomMath.NativeStep)));
            Volatile.Write(ref _zoomIndex, index);
            Update(s => s with { NativeZoom = zoom });
            _zoomAcks.Release();
            return;
        }

        var ack = Volatile.Read(ref _torchAck);
        if (ack is null) return;
        if (ServerLogParser.TryParseTorch(line, out var on) && on == _torchAckOn)
        {
            // Kegagalan Camera2 dicatat server SETELAH baris ini ("Camera error"): beri jeda singkat sebelum menganggapnya berhasil.
            _ = Task.Delay(_errorGrace).ContinueWith(_ => ack.TrySetResult(true), TaskScheduler.Default);
        }
        else if (ServerLogParser.IsCameraError(line))
        {
            ack.TrySetResult(false);
        }
    }

    private void Update(Func<CameraControlState, CameraControlState> change)
    {
        CameraControlState next;
        lock (_stateLock)
        {
            next = change(_state);
            if (next == _state) return;
            _state = next;
        }
        _publish(this, next);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _server.LineReceived -= OnLine;
    }
}
