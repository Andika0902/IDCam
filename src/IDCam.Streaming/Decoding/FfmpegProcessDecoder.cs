using System.Diagnostics;
using IDCam.Streaming.H264;
using Microsoft.Extensions.Logging;

namespace IDCam.Streaming.Decoding;

/// <summary>
/// Decoder H.264 lewat proses ffmpeg: Annex-B masuk lewat stdin, gambar BGRA mentah keluar lewat stdout.
/// Ukuran keluaran diketahui di muka (dari SPS) sehingga stdout cukup dibaca per kelipatan ukuran frame.
/// Pilihan ini sementara dan terkunci di balik <see cref="IVideoDecoder"/>; lihat docs/05-streaming.md.
/// </summary>
public sealed class FfmpegProcessDecoder : IVideoDecoder
{
    private const int MaxErrorLines = 20;

    private readonly System.Diagnostics.Process _process;
    private readonly Stream _stdin;
    private readonly Task _reader;
    private readonly Queue<string> _errors = new();
    private readonly object _errorGate = new();
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    internal static IReadOnlyList<string> BuildArguments(VideoDimensions source, VideoDimensions output, bool useHardwareAcceleration = false)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error",
            "-flags", "low_delay",   // JANGAN pakai -fflags nobuffer: pada ffmpeg 6.1 membuat frame hilang/tidak keluar (diuji)
        };
        // Akselerasi perangkat keras bersifat opt-in: jalur decode -> BGRA CPU tetap menjadi kontrak,
        // dan transfer GPU→CPU dapat lebih mahal daripada decode software pada sebagian perangkat.
        if (useHardwareAcceleration) args.AddRange(new[] { "-hwaccel", "auto" });
        args.AddRange(new[] { "-probesize", "32768", "-analyzeduration", "0", "-f", "h264", "-i", "pipe:0" });
        if (output != source)
        {
            args.Add("-vf");
            args.Add(FormattableString.Invariant($"scale={output.Width}:{output.Height}:flags=fast_bilinear"));
        }
        // Jangan biarkan output muxer menahan/menggandakan frame untuk menyelaraskan CFR:
        // preview dan kamera virtual selalu mengonsumsi frame terbaru yang benar-benar didekode.
        args.AddRange(new[] { "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-flush_packets", "1", "-f", "rawvideo", "pipe:1" });
        return args;
    }

    internal FfmpegProcessDecoder(string ffmpegPath, VideoDimensions source, VideoDimensions output, FrameHandler onFrame, ILogger logger, bool useHardwareAcceleration = false)
    {
        OutputSize = output;

        _process = new System.Diagnostics.Process
        {
            StartInfo = new ProcessStartInfo(ffmpegPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (var a in BuildArguments(source, output, useHardwareAcceleration)) _process.StartInfo.ArgumentList.Add(a);
        _process.ErrorDataReceived += (_, e) => RecordError(e.Data);

        try
        {
            _process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _process.Dispose();
            throw new StreamingException(StreamFailure.DecoderNotFound, "ffmpeg tidak dapat dijalankan. Periksa berkas ffmpeg di folder tools\\ffmpeg.", ex);
        }

        _process.BeginErrorReadLine();
        _stdin = _process.StandardInput.BaseStream;
        _reader = Task.Run(() => ReadFramesAsync(_process.StandardOutput.BaseStream, onFrame, logger));
    }

    public VideoDimensions OutputSize { get; }

    public Task Completed => _reader;

    public IReadOnlyList<string> RecentErrors { get { lock (_errorGate) return _errors.ToArray(); } }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> annexB, CancellationToken cancellationToken)
    {
        try
        {
            // Anonymous pipe tidak memerlukan FlushAsync per potongan TCP; WriteAsync sudah
            // menyerahkan byte ke pipe. Flush berulang hanya menambah syscall tanpa mempercepat frame.
            await _stdin.WriteAsync(annexB, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            throw new StreamingException(StreamFailure.NoFrames, "Decoder berhenti menerima data.", ex);
        }
    }

    private async Task ReadFramesAsync(Stream stdout, FrameHandler onFrame, ILogger logger)
    {
        var frameBytes = checked(OutputSize.Width * OutputSize.Height * 4);
        var buffer = new byte[frameBytes];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await stdout.ReadExactlyAsync(buffer, _cts.Token).ConfigureAwait(false);
                onFrame(buffer, OutputSize.Width, OutputSize.Height);
            }
        }
        catch (EndOfStreamException) { /* ffmpeg selesai atau dimatikan */ }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Pembaca frame decoder berhenti karena galat.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _cts.Cancel();
        StopProcess(_process);
        try { _stdin.Close(); } catch (IOException) { }
        try { await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { }
        _process.Dispose();
        _cts.Dispose();
    }

    internal static void StopProcess(Process process)
    {
        // Stop FFmpeg before closing the pipes. Waiting for a graceful exit can
        // stall while stdout is no longer being consumed.
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private void RecordError(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_errorGate)
        {
            if (_errors.Count >= MaxErrorLines) _errors.Dequeue();
            _errors.Enqueue(line);
        }
    }
}

public sealed class FfmpegDecoderFactory : IVideoDecoderFactory
{
    private readonly IFfmpegLocator _locator;
    private readonly ILoggerFactory _loggers;

    public FfmpegDecoderFactory(IFfmpegLocator locator, ILoggerFactory loggers)
    {
        _locator = locator;
        _loggers = loggers;
    }

    public void EnsureAvailable() => _ = LocateOrThrow();

    private string LocateOrThrow() => _locator.Locate() ?? throw new StreamingException(StreamFailure.DecoderNotFound,
        "ffmpeg tidak ditemukan. Letakkan ffmpeg.exe di folder tools\\ffmpeg di samping IDCam.exe, atau tambahkan ke PATH.");

    public IVideoDecoder Create(VideoDimensions source, int previewMaxWidth, FrameHandler onFrame)
    {
        var path = LocateOrThrow();
        var output = PreviewSizing.Fit(source, previewMaxWidth);
        var hardware = string.Equals(Environment.GetEnvironmentVariable("IDCAM_FFMPEG_HWACCEL"), "auto", StringComparison.OrdinalIgnoreCase);
        if (hardware) _loggers.CreateLogger<FfmpegProcessDecoder>().LogInformation("FFmpeg hardware decode diminta melalui IDCAM_FFMPEG_HWACCEL=auto; FFmpeg dapat fallback sesuai build dan perangkat.");
        return new FfmpegProcessDecoder(path, source, output, onFrame, _loggers.CreateLogger<FfmpegProcessDecoder>(), hardware);
    }
}
