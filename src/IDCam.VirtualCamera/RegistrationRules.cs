using Microsoft.Win32;

namespace IDCam.VirtualCamera;

internal enum RegistrationHive { CurrentUser, LocalMachine }

/// <summary>
/// Satu lokasi registri tempat IDCam ditemukan: hive dan tampilan (64/32 bit) tertentu.
/// <see cref="ServerPath"/> = nilai bawaan <c>InprocServer32</c> (null bila kunci itu tidak ada).
/// <see cref="InstanceKeyPresent"/> = entri perangkat pada kategori Video Capture Sources ada; <see cref="InstanceClsid"/> dan
/// <see cref="InstanceFriendlyName"/> adalah nilai <c>CLSID</c> dan <c>FriendlyName</c> pada entri itu (null bila tidak ada).
/// <see cref="FilterMapperDataPresent"/> = ada kunci data pemeta filter bernama CLSID IDCam (<c>Filter\{clsid}</c> atau entri kategori filter lama).
/// </summary>
internal sealed record RegisteredLocation(
    RegistrationHive Hive,
    RegistryView View,
    string? ServerPath,
    bool InstanceKeyPresent,
    string? InstanceClsid = null,
    string? InstanceFriendlyName = null,
    bool FilterMapperDataPresent = false);

[Flags]
internal enum RegistrationProblem
{
    None = 0,
    /// <summary>Tidak ada apa pun yang terdaftar pada tampilan ini.</summary>
    NotRegistered = 1,
    /// <summary>Kunci <c>InprocServer32</c> tidak ada.</summary>
    ServerKeyMissing = 2,
    /// <summary><c>InprocServer32</c> menunjuk ke berkas selain DLL hasil staging yang diharapkan.</summary>
    ServerPathMismatch = 4,
    /// <summary>DLL hasil staging yang diharapkan tidak ada di disk.</summary>
    DllFileMissing = 8,
    /// <summary>Entri perangkat pada kategori Video Capture Sources tidak ada.</summary>
    InstanceKeyMissing = 16,
    /// <summary>Nilai <c>CLSID</c> pada entri perangkat bukan CLSID IDCam.</summary>
    InstanceClsidWrong = 32,
    /// <summary>Nilai <c>FriendlyName</c> pada entri perangkat bukan nama IDCam.</summary>
    FriendlyNameWrong = 64,
    /// <summary>Tampilan x64 dan x86 dilayani hive berbeda (mis. x64 dari HKCU, x86 dari HKLM).</summary>
    HiveMismatchAcrossViews = 128,
}

internal sealed record ViewExpectation(RegistryView View, string ExpectedPath);

/// <summary>Hasil penilaian per tampilan registri ditambah konsistensi antar tampilan.</summary>
internal sealed record RegistrationReport(IReadOnlyDictionary<RegistryView, RegistrationProblem> Views, RegistrationProblem Cross)
{
    public bool IsHealthy => Cross == RegistrationProblem.None && Views.Values.All(p => p == RegistrationProblem.None);

    public string Describe()
    {
        var parts = Views.Where(v => v.Value != RegistrationProblem.None).Select(v => $"{RegistrationRules.ViewKey(v.Key)}: {v.Value}").ToList();
        if (Cross != RegistrationProblem.None) parts.Add($"antar tampilan: {Cross}");
        return parts.Count == 0 ? "sehat" : string.Join("; ", parts);
    }
}

/// <summary>Aturan penilaian pendaftaran, dipisah dari akses registri supaya dapat dites tanpa menyentuh registri sungguhan.</summary>
internal static class RegistrationRules
{
    public const string ExpectedClsid = "{9D2C1F4A-6B7E-4E83-A15C-3B8F5D0A7E21}";
    public const string ExpectedFriendlyName = "IDCam Virtual Camera";

    /// <summary>
    /// Pendaftaran server yang benar-benar dipakai COM untuk proses biasa (tanpa elevasi) pada satu tampilan: HKCU lebih dulu, baru HKLM.
    /// Pendaftaran HKLM yang tertimpa HKCU tidak berpengaruh bagi proses biasa.
    /// </summary>
    public static RegisteredLocation? Effective(IEnumerable<RegisteredLocation> all, RegistryView view)
    {
        RegisteredLocation? machine = null;
        foreach (var location in all)
        {
            if (location.View != view || location.ServerPath is null) continue;
            if (location.Hive == RegistrationHive.CurrentUser) return location;
            machine ??= location;
        }
        return machine;
    }

    /// <summary>
    /// Entri perangkat yang dilihat enumerator DirectShow: HKCU menimpa HKLM (tampilan HKCR gabungan), jadi entri HKCU yang rusak
    /// menutupi entri HKLM yang benar. Dipilih terpisah dari server karena kunci-kunci itu bisa berada di hive berbeda.
    /// </summary>
    public static RegisteredLocation? EffectiveInstance(IEnumerable<RegisteredLocation> all, RegistryView view)
    {
        RegisteredLocation? machine = null;
        foreach (var location in all)
        {
            if (location.View != view || !location.InstanceKeyPresent) continue;
            if (location.Hive == RegistrationHive.CurrentUser) return location;
            machine ??= location;
        }
        return machine;
    }

    /// <summary>Menilai satu tampilan registri terhadap DLL hasil staging yang diharapkan. <see cref="RegistrationProblem.None"/> berarti sehat.</summary>
    public static RegistrationProblem Diagnose(IEnumerable<RegisteredLocation> all, RegistryView view, string expectedPath, Func<string, bool> fileExists)
    {
        var inView = all.Where(l => l.View == view).ToList();
        if (inView.Count == 0) return RegistrationProblem.NotRegistered;

        var problems = RegistrationProblem.None;

        var server = Effective(inView, view);
        if (server is null) problems |= RegistrationProblem.ServerKeyMissing;
        else if (!SamePath(server.ServerPath!, expectedPath)) problems |= RegistrationProblem.ServerPathMismatch;

        if (!fileExists(expectedPath)) problems |= RegistrationProblem.DllFileMissing;

        var instance = EffectiveInstance(inView, view);
        if (instance is null) problems |= RegistrationProblem.InstanceKeyMissing;
        else
        {
            if (!ClsidEquals(instance.InstanceClsid, ExpectedClsid)) problems |= RegistrationProblem.InstanceClsidWrong;
            if (!string.Equals(instance.InstanceFriendlyName, ExpectedFriendlyName, StringComparison.Ordinal)) problems |= RegistrationProblem.FriendlyNameWrong;
        }
        return problems;
    }

    /// <summary>Menilai semua tampilan yang diharapkan, ditambah konsistensi hive antar tampilan.</summary>
    public static RegistrationReport Evaluate(IEnumerable<RegisteredLocation> all, IReadOnlyList<ViewExpectation> expectations, Func<string, bool> fileExists)
    {
        var list = all as IReadOnlyList<RegisteredLocation> ?? all.ToList();
        var views = new Dictionary<RegistryView, RegistrationProblem>();
        foreach (var expectation in expectations)
            views[expectation.View] = Diagnose(list, expectation.View, expectation.ExpectedPath, fileExists);

        var cross = RegistrationProblem.None;
        if (expectations.Count > 1)
        {
            var hives = expectations.Select(e => Effective(list, e.View)?.Hive).ToList();
            if (hives.All(h => h is not null) && hives.Distinct().Count() > 1) cross |= RegistrationProblem.HiveMismatchAcrossViews;
        }
        return new RegistrationReport(views, cross);
    }

    /// <summary>True bila satu tampilan sehat. Dipertahankan sebagai pembungkus <see cref="Diagnose"/>.</summary>
    public static bool IsHealthy(IEnumerable<RegisteredLocation> all, RegistryView view, string expectedPath, Func<string, bool> fileExists) =>
        Diagnose(all, view, expectedPath, fileExists) == RegistrationProblem.None;

    /// <summary>Semua lokasi yang menunjuk ke DLL yang tidak ada, atau ke DLL selain yang diharapkan, atau tinggal entri yatim.</summary>
    public static IReadOnlyList<RegisteredLocation> Stale(IEnumerable<RegisteredLocation> all, Func<string, string?> expectedFor, Func<string, bool> fileExists)
    {
        var result = new List<RegisteredLocation>();
        foreach (var location in all)
        {
            if (location.ServerPath is null) { if (location.InstanceKeyPresent || location.FilterMapperDataPresent) result.Add(location); continue; }
            var expected = expectedFor(ViewKey(location.View));
            if (!fileExists(location.ServerPath) || (expected is not null && !SamePath(location.ServerPath, expected))) result.Add(location);
        }
        return result;
    }

    public static string ViewKey(RegistryView view) => view == RegistryView.Registry32 ? "x86" : "x64";

    public static bool ClsidEquals(string? a, string b) => a is not null && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

    public static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    internal static string Normalize(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        try { return Path.GetFullPath(expanded); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return expanded; }
    }
}
