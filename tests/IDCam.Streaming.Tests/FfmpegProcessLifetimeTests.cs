using System.Diagnostics;
using IDCam.Streaming.Decoding;
using Xunit;

namespace IDCam.Streaming.Tests;

public sealed class FfmpegProcessLifetimeTests
{
    [Fact]
    public async Task StopProcess_TerminatesRunningChild_AndAcceptsAlreadyExitedChild()
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
                : "/bin/sleep",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("Start-Sleep -Seconds 30");
        }
        else
        {
            start.ArgumentList.Add("30");
        }

        using var process = Process.Start(start)!;
        try
        {
            FfmpegProcessDecoder.StopProcess(process);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(process.HasExited);
            FfmpegProcessDecoder.StopProcess(process);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
