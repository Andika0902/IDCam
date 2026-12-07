using IDCam.Adb.Process;

namespace IDCam.Adb.Tests;

internal sealed class FakeProcessRunner : IProcessRunner
{
    public List<(string File, string[] Args, string? Stdin)> Calls { get; } = new();
    public Func<string[], ProcessResult> Handler { get; set; } = _ => new ProcessResult(0, "", "", false);

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, string? stdin, CancellationToken cancellationToken)
    {
        var args = arguments.ToArray();
        Calls.Add((fileName, args, stdin));
        return Task.FromResult(Handler(args));
    }
}

internal sealed class FixedLocator : IAdbLocator
{
    public string? Path { get; set; } = "adb";
    public string? Locate() => Path;
}
