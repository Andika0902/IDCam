namespace IDCam.Infrastructure;

/// <summary>Lokasi data per-pengguna. Tidak butuh hak administrator.</summary>
public sealed class AppPaths
{
    public AppPaths(string? rootOverride = null)
    {
        Root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IDCam");
    }

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    /// <summary>Pilihan bahasa installer sekali pakai, disimpan di profil pengguna (bukan folder Program Files).</summary>
    public string InstallerLanguageFile => Path.Combine(Root, "installer-language.txt");
    public string LogDirectory => Path.Combine(Root, "logs");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogDirectory);
    }
}
