namespace IDCam.Adb;

public interface IAdbLocator
{
    /// <summary>Path lengkap adb.exe, atau null bila tidak ditemukan.</summary>
    string? Locate();
}

/// <summary>
/// Mencari adb.exe berurutan: (1) tools\platform-tools di samping IDCam, (2) PATH,
/// (3) ANDROID_HOME / ANDROID_SDK_ROOT, (4) %LOCALAPPDATA%\Android\Sdk\platform-tools.
/// IDCam tidak mengunduh adb sendiri; bundling dengan hash terpin menjadi tugas fase installer.
/// </summary>
public sealed class AdbLocator : IAdbLocator
{
    private readonly string _baseDirectory;
    private readonly Func<string, string?> _getEnv;
    private readonly Func<string, bool> _fileExists;
    private readonly string _exeName;

    public AdbLocator() : this(AppContext.BaseDirectory, Environment.GetEnvironmentVariable, File.Exists, OperatingSystem.IsWindows() ? "adb.exe" : "adb") { }

    internal AdbLocator(string baseDirectory, Func<string, string?> getEnv, Func<string, bool> fileExists, string exeName)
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
            try
            {
                if (_fileExists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    private IEnumerable<string> Candidates()
    {
        yield return Path.Combine(_baseDirectory, "tools", "platform-tools", _exeName);

        var path = _getEnv("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = dir.Trim().Trim('"');
                if (trimmed.Length > 0 && Path.IsPathRooted(trimmed))
                    yield return Path.Combine(trimmed, _exeName);
            }
        }

        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            var root = _getEnv(variable);
            if (!string.IsNullOrWhiteSpace(root) && Path.IsPathRooted(root))
                yield return Path.Combine(root, "platform-tools", _exeName);
        }

        var local = _getEnv("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(local) && Path.IsPathRooted(local))
            yield return Path.Combine(local, "Android", "Sdk", "platform-tools", _exeName);
    }
}
