using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace IDCam.VirtualCamera;

/// <summary>Kunci registri milik IDCam. Semua dinamai dengan CLSID IDCam, jadi menghapusnya tidak menyentuh kamera atau filter lain.</summary>
internal static class RegistrationKeys
{
    public const string Clsid = RegistrationRules.ExpectedClsid;
    /// <summary>Kategori "Video Capture Sources".</summary>
    public const string VideoInputCategory = "{860BB310-5D01-11D0-BD3B-00A0C911CE86}";
    /// <summary>Kategori "DirectShow Filters" (CLSID_LegacyAmFilterCategory), tempat IFilterMapper2 mendaftar bila tanpa kategori.</summary>
    public const string LegacyFilterCategory = "{083863F1-70DE-11D0-BD40-00A0C911CE86}";

    public static readonly string ClassKey = $@"Software\Classes\CLSID\{Clsid}";
    public static readonly string ServerKey = ClassKey + @"\InprocServer32";
    public static readonly string InstanceKey = $@"Software\Classes\CLSID\{VideoInputCategory}\Instance\{Clsid}";
    /// <summary>Data pemeta filter yang mungkin ditulis IFilterMapper2 (hanya pada pendaftaran semua pengguna), semuanya dinamai CLSID IDCam.</summary>
    public static readonly string FilterKey = $@"Software\Classes\Filter\{Clsid}";
    public static readonly string LegacyInstanceKey = $@"Software\Classes\CLSID\{LegacyFilterCategory}\Instance\{Clsid}";

    /// <summary>Urutan penghapusan: cabang dulu, lalu kunci CLSID.</summary>
    public static readonly string[] OwnedKeys = { InstanceKey, LegacyInstanceKey, FilterKey, ClassKey };
}

/// <summary>Hasil pembacaan registri. <see cref="Complete"/> false bila ada hive/tampilan yang tidak terbaca, sehingga "tidak ada" tidak boleh disimpulkan.</summary>
internal sealed record RegistrationSnapshot(IReadOnlyList<RegisteredLocation> Locations, bool Complete);

/// <summary>Akses registri untuk pendaftaran IDCam; dipisah agar logika driver dapat dites dengan registri palsu.</summary>
internal interface IRegistrationStore
{
    RegistrationSnapshot Read();

    /// <summary>Menghapus kunci milik IDCam dari HKCU pada tampilan yang tercantum. Tidak butuh administrator.</summary>
    string DeleteCurrentUser(IReadOnlyList<RegisteredLocation> locations);

    /// <summary>Menghapus kunci milik IDCam dari HKLM pada tampilan yang tercantum (butuh administrator; UAC).</summary>
    Task<string> DeleteMachineAsync(IReadOnlyList<RegisteredLocation> locations, CancellationToken cancellationToken);
}

internal sealed class RegistryRegistrationStore : IRegistrationStore
{
    private readonly ILogger _logger;
    private readonly Func<string, string, CancellationToken, Task<string>> _runElevated;

    public RegistryRegistrationStore(ILogger logger, Func<string, string, CancellationToken, Task<string>> runElevated)
    {
        _logger = logger;
        _runElevated = runElevated;
    }

    public RegistrationSnapshot Read()
    {
        var result = new List<RegisteredLocation>();
        var complete = true;
        var views = Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 };
        foreach (var hive in new[] { RegistrationHive.CurrentUser, RegistrationHive.LocalMachine })
        foreach (var view in views)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive == RegistrationHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
                using var server = root.OpenSubKey(RegistrationKeys.ServerKey);
                using var instance = root.OpenSubKey(RegistrationKeys.InstanceKey);
                using var filter = root.OpenSubKey(RegistrationKeys.FilterKey);
                using var legacy = root.OpenSubKey(RegistrationKeys.LegacyInstanceKey);

                var path = server?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(path)) path = null;
                var extras = filter is not null || legacy is not null;
                if (path is null && instance is null && !extras) continue;

                result.Add(new RegisteredLocation(hive, view, path, instance is not null,
                    instance?.GetValue("CLSID") as string, instance?.GetValue("FriendlyName") as string, extras));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                complete = false;
                _logger.LogWarning(ex, "Registri {Hive}/{View} tidak dapat dibaca.", hive, view);
            }
        }
        return new RegistrationSnapshot(result, complete);
    }

    public string DeleteCurrentUser(IReadOnlyList<RegisteredLocation> locations)
    {
        var notes = new List<string>();
        foreach (var location in locations)
        {
            var label = RegistrationRules.ViewKey(location.View);
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, location.View);
                foreach (var key in RegistrationKeys.OwnedKeys) root.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
                notes.Add($"{label} dihapus");
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                _logger.LogWarning(ex, "Kunci IDCam di HKCU ({View}) gagal dihapus.", label);
                notes.Add($"{label} gagal: {ex.Message}");
            }
        }
        return string.Join(", ", notes);
    }

    public Task<string> DeleteMachineAsync(IReadOnlyList<RegisteredLocation> locations, CancellationToken cancellationToken)
    {
        // Satu proses administrator (reg.exe) untuk semua kunci. Hanya kunci bernama CLSID IDCam yang dihapus. reg.exe mengembalikan 1 untuk kunci yang
        // tidak ada; hasil sebenarnya dinilai pemanggil dengan membaca ulang registri.
        var commands = new List<string>();
        foreach (var location in locations)
        {
            var view = location.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64";
            foreach (var key in RegistrationKeys.OwnedKeys) commands.Add($@"reg delete HKLM\{key} /f {view}");
        }
        var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        return _runElevated(cmd, "/s /c \"" + string.Join(" & ", commands) + "\"", cancellationToken);
    }
}
