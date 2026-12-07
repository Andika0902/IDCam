using System.Diagnostics;
using System.Text;

namespace IDCam.Adb.Process;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

public interface IProcessRunner
{
    /// <param name="stdin">Dikirim lewat stdin (mis. kode pairing) agar tidak terlihat di daftar proses.</param>
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, string? stdin, CancellationToken cancellationToken);
}

/// <summary>Menjalankan proses tanpa shell (ArgumentList), dengan timeout, pembatalan, dan batas keluaran.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxOutputChars = 1_000_000;

    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, string? stdin, CancellationToken cancellationToken)
    {
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);

        var stdout = new BoundedBuffer(MaxOutputChars);
        var stderr = new BoundedBuffer(MaxOutputChars);
        var outputClosed = new TaskCompletionSource();
        var errorClosed = new TaskCompletionSource();
        process.OutputDataReceived += (_, e) => { if (e.Data is null) outputClosed.TrySetResult(); else stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is null) errorClosed.TrySetResult(); else stderr.AppendLine(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (stdin is not null)
        {
            try
            {
                await process.StandardInput.WriteLineAsync(stdin.AsMemory(), cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException) { /* proses sudah selesai sebelum membaca stdin */ }
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            // Pastikan aliran keluaran habis dibaca.
            await Task.WhenAll(outputClosed.Task, errorClosed.Task).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return new ProcessResult(-1, stdout.ToString(), stderr.ToString(), TimedOut: true);
        }
        catch (TimeoutException) { /* keluaran sudah cukup; lanjutkan */ }

        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString(), TimedOut: false);
    }

    private static void TryKill(System.Diagnostics.Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private sealed class BoundedBuffer
    {
        private readonly StringBuilder _sb = new();
        private readonly int _max;
        private readonly object _lock = new();
        public BoundedBuffer(int max) => _max = max;

        public void AppendLine(string line)
        {
            lock (_lock)
            {
                if (_sb.Length >= _max) return;
                _sb.AppendLine(line);
            }
        }

        public override string ToString() { lock (_lock) return _sb.ToString(); }
    }
}
