namespace IDCam.Streaming.Decoding;

public interface IFfmpegLocator
{
    /// <summary>Path ffmpeg(.exe), atau null bila tidak ditemukan.</summary>
    string? Locate();
}

/// <summary>Mencari ffmpeg berurutan: tools\ffmpeg di samping IDCam, lalu PATH. IDCam tidak mengunduh ffmpeg sendiri.</summary>
public sealed class FfmpegLocator : IFfmpegLocator
{
    private readonly string _baseDirectory;
    private readonly Func<string, string?> _getEnv;
    private readonly Func<string, bool> _fileExists;
    private readonly string _exeName;

    public FfmpegLocator() : this(AppContext.BaseDirectory, Environment.GetEnvironmentVariable, File.Exists, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg") { }

    internal FfmpegLocator(string baseDirectory, Func<string, string?> getEnv, Func<string, bool> fileExists, string exeName)
    {
        _baseDirectory = baseDirectory;
        _getEnv = getEnv;
        _fileExists = fileExists;
        _exeName = exeName;
    }

    public string? Locate()
    {
        foreach (var candidate in Candidates())
        {
            try { if (_fileExists(candidate)) return candidate; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    private IEnumerable<string> Candidates()
    {
        yield return Path.Combine(_baseDirectory, "tools", "ffmpeg", _exeName);
        var path = _getEnv("PATH");
        if (string.IsNullOrEmpty(path)) yield break;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (trimmed.Length > 0 && Path.IsPathRooted(trimmed)) yield return Path.Combine(trimmed, _exeName);
        }
    }
}
