using System.Diagnostics;

namespace IDCam.Streaming.Device;

/// <summary>Proses berumur panjang (server scrcpy via adb shell, atau decoder). Keluaran dikuras terus agar proses tidak macet.</summary>
public interface IRunningProcess : IAsyncDisposable
{
    /// <summary>Selesai dengan exit code ketika proses berakhir.</summary>
    Task<int> Exited { get; }

    /// <summary>Beberapa baris terakhir stdout+stderr (untuk diagnosis; jangan ditampilkan mentah ke pengguna).</summary>
    IReadOnlyList<string> RecentOutput { get; }

    /// <summary>Dipicu pada thread latar untuk setiap baris stdout/stderr baru. Dipakai membaca konfirmasi dari server scrcpy (log torch/zoom).</summary>
    event Action<string>? LineReceived;

    void Kill();
}

public interface IProcessHost
{
    IRunningProcess Start(string fileName, IReadOnlyList<string> arguments);
}

public sealed class ProcessHost : IProcessHost
{
    public IRunningProcess Start(string fileName, IReadOnlyList<string> arguments) => new RunningProcess(fileName, arguments);

    private sealed class RunningProcess : IRunningProcess
    {
        private const int MaxLines = 40;
        private readonly System.Diagnostics.Process _process;
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Queue<string> _lines = new();
        private readonly object _gate = new();

        public RunningProcess(string fileName, IReadOnlyList<string> arguments)
        {
            _process = new System.Diagnostics.Process
            {
                StartInfo = new ProcessStartInfo(fileName)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                },
                EnableRaisingEvents = true
            };
            foreach (var a in arguments) _process.StartInfo.ArgumentList.Add(a);

            _process.OutputDataReceived += (_, e) => Record(e.Data);
            _process.ErrorDataReceived += (_, e) => Record(e.Data);
            _process.Exited += (_, _) =>
            {
                try { _exited.TrySetResult(_process.ExitCode); }
                catch (InvalidOperationException) { _exited.TrySetResult(-1); }
            };

            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        public event Action<string>? LineReceived;

        public Task<int> Exited => _exited.Task;

        public IReadOnlyList<string> RecentOutput { get { lock (_gate) return _lines.ToArray(); } }

        public void Kill()
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        public ValueTask DisposeAsync()
        {
            Kill();
            _process.Dispose();
            return ValueTask.CompletedTask;
        }

        private void Record(string? line)
        {
            if (line is null) return;
            lock (_gate)
            {
                if (_lines.Count >= MaxLines) _lines.Dequeue();
                _lines.Enqueue(line);
            }
            try { LineReceived?.Invoke(line); }
            catch (Exception) { /* pelanggan tidak boleh mematikan pembaca keluaran */ }
        }
    }
}
