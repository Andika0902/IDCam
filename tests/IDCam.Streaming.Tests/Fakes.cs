using System.Net;
using System.Net.Sockets;
using IDCam.Adb;
using IDCam.Adb.Process;
using IDCam.Streaming.Decoding;
using IDCam.Streaming.Device;
using IDCam.Streaming.H264;

namespace IDCam.Streaming.Tests;

internal sealed class FakeRunner : IProcessRunner
{
    public List<string[]> Calls { get; } = new();
    public Func<string[], ProcessResult> Handler { get; set; } = _ => new ProcessResult(0, "", "", false);

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, string? stdin, CancellationToken cancellationToken)
    {
        var args = arguments.ToArray();
        lock (Calls) Calls.Add(args);
        return Task.FromResult(Handler(args));
    }
}

internal sealed class FixedAdbLocator : IAdbLocator
{
    public string? Path { get; set; } = "adb";
    public string? Locate() => Path;
}

internal sealed class FakeProcess : IRunningProcess
{
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<int> Exited => _exited.Task;
    public event Action<string>? LineReceived;
    /// <summary>Mensimulasikan satu baris log dari server scrcpy (dipakai server asli untuk mengonfirmasi perintah kamera).</summary>
    public void EmitLine(string line) => LineReceived?.Invoke(line);
    public IReadOnlyList<string> RecentOutput { get; set; } = Array.Empty<string>();
    public bool Killed { get; private set; }
    public void Kill() { Killed = true; _exited.TrySetResult(137); }
    public void ExitNow(int code = 1) => _exited.TrySetResult(code);
    public ValueTask DisposeAsync() { Kill(); return ValueTask.CompletedTask; }
}

/// <summary>Ponsel palsu: soket TCP lokal yang menyajikan byte H.264 pada koneksi ke-N.</summary>
internal sealed class FakeDevice : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private int _connections;
    private readonly object _roleLock = new();
    private bool _expectControl;
    private TaskCompletionSource? _claim;
    private readonly List<byte> _controlBytes = new();
    private int _controlConnections;

    /// <summary>Semua byte yang diterima lewat soket kontrol (koneksi kedua setiap sesi).</summary>
    public byte[] ControlBytes { get { lock (_controlBytes) return _controlBytes.ToArray(); } }
    public int ControlConnections => Volatile.Read(ref _controlConnections);

    /// <summary>Koneksi yang indeksnya (mulai 0) &lt; nilai ini langsung ditutup, seperti adb forward sebelum server siap.</summary>
    public int RejectFirst { get; set; }
    public byte[] Payload { get; set; } = Array.Empty<byte>();
    public int ChunkSize { get; set; } = 4096;
    public bool KeepOpenAfterPayload { get; set; } = true;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Connections => Volatile.Read(ref _connections);

    public FakeDevice()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                var index = Interlocked.Increment(ref _connections) - 1;
                _ = Task.Run(() => ServeAsync(client, index));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client, int index)
    {
        using (client)
        {
            if (index < RejectFirst) return;

            // Seperti server scrcpy: koneksi pertama = video (1 byte konfirmasi dikirim segera), koneksi berikutnya = kontrol.
            // Video baru mengalir setelah soket kontrol diterima.
            bool isControl;
            TaskCompletionSource? claim;
            lock (_roleLock)
            {
                if (_expectControl) { _expectControl = false; isControl = true; claim = _claim; }
                else { _expectControl = true; isControl = false; claim = _claim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); }
            }
            if (isControl)
            {
                Interlocked.Increment(ref _controlConnections);
                claim?.TrySetResult();
                try
                {
                    var buffer = new byte[256];
                    var control = client.GetStream();
                    while (true)
                    {
                        var n = await control.ReadAsync(buffer, _cts.Token);
                        if (n == 0) break;
                        lock (_controlBytes) _controlBytes.AddRange(buffer.AsSpan(0, n).ToArray());
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
                return;
            }

            try
            {
                var stream = client.GetStream();
                await stream.WriteAsync(new byte[] { 0 }, _cts.Token);
                await claim!.Task.WaitAsync(TimeSpan.FromSeconds(3), _cts.Token);
                for (var offset = 0; offset < Payload.Length; offset += ChunkSize)
                {
                    await stream.WriteAsync(Payload.AsMemory(offset, Math.Min(ChunkSize, Payload.Length - offset)), _cts.Token);
                    await Task.Delay(5, _cts.Token);
                }
                if (KeepOpenAfterPayload) await Task.Delay(Timeout.Infinite, _cts.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }
}

internal sealed class FakeStreamAdb : IStreamAdb
{
    private readonly FakeDevice _device;
    public FakeStreamAdb(FakeDevice device) => _device = device;

    public List<string> Log { get; } = new();
    public FakeProcess? Server { get; private set; }
    public bool ServerExitsImmediately { get; set; }
    /// <summary>Bila diisi dan bernilai true untuk argumen server, server langsung berhenti (mis. kamera tujuan tidak bisa dibuka).</summary>
    public Func<IReadOnlyList<string>, bool>? ServerExitsWhen { get; set; }
    public IReadOnlyList<string> ServerOutputOnExit { get; set; } = Array.Empty<string>();
    public int PushCount => Log.Count(l => l == "push");
    public IReadOnlyList<string>? LastServerArguments { get; private set; }

    /// <summary>Semua server yang pernah dijalankan, berurutan, beserta argumennya.</summary>
    public List<FakeProcess> Servers { get; } = new();
    public List<IReadOnlyList<string>> ServerArguments { get; } = new();
    /// <summary>Jumlah server hidup terbanyak pada satu saat (termasuk yang baru dimulai). Harus 1 bila tidak pernah ada sesi ganda.</summary>
    public int MaxConcurrentServers { get; private set; }

    /// <summary>Keluaran palsu pemeriksaan kamera. Kosong = tidak ada kamera yang dikenali.</summary>
    public string CameraListOutput { get; set; } = "";
    public string DumpsysOutput { get; set; } = "";
    public string FeaturesOutput { get; set; } = "";
    public bool ListCamerasFails { get; set; }
    public VideoDimensions? DisplaySize { get; set; } = new(2400, 1080);
    public Task<VideoDimensions?> GetDisplaySizeAsync(string serial, CancellationToken cancellationToken) => Task.FromResult(DisplaySize);
    public int ListCamerasCalls => Log.Count(l => l == "list-cameras");

    public Task<string> ListCamerasAsync(string serial, CancellationToken cancellationToken)
    {
        lock (Log) Log.Add("list-cameras");
        return ListCamerasFails ? Task.FromException<string>(new StreamingException(StreamFailure.ControlFailed, "gagal")) : Task.FromResult(CameraListOutput);
    }
    public Task<string> DumpCameraServiceAsync(string serial, CancellationToken cancellationToken) { lock (Log) Log.Add("dumpsys"); return Task.FromResult(DumpsysOutput); }
    public Task<string> ListFeaturesAsync(string serial, CancellationToken cancellationToken) { lock (Log) Log.Add("features"); return Task.FromResult(FeaturesOutput); }

    public Task PushServerAsync(string serial, string localPath, CancellationToken cancellationToken) { lock (Log) Log.Add("push"); return Task.CompletedTask; }
    public Task<int> ForwardAsync(string serial, string socketName, CancellationToken cancellationToken) { lock (Log) Log.Add("forward"); return Task.FromResult(_device.Port); }
    public Task RemoveForwardAsync(string serial, int port) { lock (Log) Log.Add("remove-forward"); return Task.CompletedTask; }
    public Task RemoveServerFileAsync(string serial) { lock (Log) Log.Add("remove-server"); return Task.CompletedTask; }

    public IRunningProcess StartServer(string serial, IReadOnlyList<string> serverArguments)
    {
        lock (Log) Log.Add("start-server");
        LastServerArguments = serverArguments;
        Server = new FakeProcess();
        lock (Servers)
        {
            Servers.Add(Server);
            ServerArguments.Add(serverArguments);
            MaxConcurrentServers = Math.Max(MaxConcurrentServers, Servers.Count(p => !p.Killed && !p.Exited.IsCompleted));
        }
        if (ServerExitsImmediately || ServerExitsWhen?.Invoke(serverArguments) == true)
        {
            Server.RecentOutput = ServerOutputOnExit;
            Server.ExitNow(1);
        }
        return Server;
    }
}

internal sealed class FakeServerFile : IScrcpyServerFile
{
    public Task<string> ResolveVerifiedAsync(CancellationToken cancellationToken) => Task.FromResult("scrcpy-server-test");
}

/// <summary>Decoder palsu: satu gambar hitam setiap kali menerima data. Tidak membutuhkan ffmpeg.</summary>
internal sealed class FakeDecoderFactory : IVideoDecoderFactory
{
    public bool Available { get; set; } = true;
    public VideoDimensions? LastSource { get; private set; }

    /// <summary>Semua decoder yang pernah dibuat, berurutan (satu per sesi).</summary>
    public List<FakeDecoder> Created { get; } = new();

    public void EnsureAvailable()
    {
        if (!Available) throw new StreamingException(StreamFailure.DecoderNotFound, "ffmpeg tidak ditemukan.");
    }

    public IVideoDecoder Create(VideoDimensions source, int previewMaxWidth, FrameHandler onFrame)
    {
        LastSource = source;
        var decoder = new FakeDecoder(PreviewSizing.Fit(source, previewMaxWidth), onFrame);
        lock (Created) Created.Add(decoder);
        return decoder;
    }

    internal sealed class FakeDecoder : IVideoDecoder
    {
        private readonly FrameHandler _onFrame;
        private readonly byte[] _frame;
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeDecoder(VideoDimensions size, FrameHandler onFrame)
        {
            OutputSize = size;
            _onFrame = onFrame;
            _frame = new byte[size.Width * size.Height * 4];
        }

        public VideoDimensions OutputSize { get; }
        public Task Completed => _done.Task;
        public IReadOnlyList<string> RecentErrors => Array.Empty<string>();

        public ValueTask WriteAsync(ReadOnlyMemory<byte> annexB, CancellationToken cancellationToken)
        {
            _onFrame(_frame, OutputSize.Width, OutputSize.Height);
            return ValueTask.CompletedTask;
        }

        public bool Disposed { get; private set; }

        /// <summary>Mensimulasikan gambar yang terlambat keluar dari decoder (thread decoder), termasuk setelah decoder dibuang.</summary>
        public void EmitFrame() => _onFrame(_frame, OutputSize.Width, OutputSize.Height);

        public ValueTask DisposeAsync() { Disposed = true; _done.TrySetResult(); return ValueTask.CompletedTask; }
    }
}
