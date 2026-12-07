using Microsoft.Win32;
using Xunit;

namespace IDCam.VirtualCamera.Tests;

public class RegistrationRulesTests
{
    private const string Expected64 = @"C:\Users\u\AppData\Local\IDCam\vcam\abc123\x64\idcam_vcam.dll";
    private const string Expected86 = @"C:\Users\u\AppData\Local\IDCam\vcam\abc123\x86\idcam_vcam.dll";
    private const string Old64 = @"C:\Users\u\AppData\Local\IDCam\vcam\old000\x64\idcam_vcam.dll";
    private const string Legacy = @"D:\Projects\IDCam\tools\vcam\x64\IDCamVirtualCamera.dll";

    private const RegistrationHive User = RegistrationHive.CurrentUser;
    private const RegistrationHive Machine = RegistrationHive.LocalMachine;

    /// <summary>Lokasi yang sehat: server, entri perangkat, CLSID, dan FriendlyName semuanya benar.</summary>
    private static RegisteredLocation Good(RegistrationHive hive, RegistryView view, string path) =>
        new(hive, view, path, InstanceKeyPresent: true, RegistrationRules.ExpectedClsid, RegistrationRules.ExpectedFriendlyName);

    private static bool Exists(string path) => path != Old64 && path != Legacy;

    private static RegistrationProblem Diagnose(IEnumerable<RegisteredLocation> all, RegistryView view = RegistryView.Registry64, string? expected = null, Func<string, bool>? exists = null) =>
        RegistrationRules.Diagnose(all, view, expected ?? Expected64, exists ?? (_ => true));

    private static IReadOnlyList<ViewExpectation> Both() => new[] { new ViewExpectation(RegistryView.Registry64, Expected64), new ViewExpectation(RegistryView.Registry32, Expected86) };

    // ---- Sehat ----

    [Fact]
    public void Healthy_when_server_instance_clsid_name_and_file_are_all_correct()
    {
        Assert.Equal(RegistrationProblem.None, Diagnose(new[] { Good(User, RegistryView.Registry64, Expected64) }));
    }

    [Fact]
    public void Clsid_comparison_ignores_case_and_surrounding_spaces()
    {
        var location = Good(User, RegistryView.Registry64, Expected64) with { InstanceClsid = "  {9d2c1f4a-6b7e-4e83-a15c-3b8f5d0a7e21} " };
        Assert.Equal(RegistrationProblem.None, Diagnose(new[] { location }));
    }

    [Fact]
    public void Hklm_alone_is_used_when_there_is_no_hkcu()
    {
        Assert.Equal(RegistrationProblem.None, Diagnose(new[] { Good(Machine, RegistryView.Registry64, Expected64) }));
    }

    // ---- Setiap kondisi tidak valid ----

    [Fact]
    public void Wrong_friendly_name_is_unhealthy()
    {
        var location = Good(User, RegistryView.Registry64, Expected64) with { InstanceFriendlyName = "Kamera Lain" };
        Assert.Equal(RegistrationProblem.FriendlyNameWrong, Diagnose(new[] { location }));
    }

    [Theory]
    [InlineData("idcam virtual camera")]   // beda huruf besar/kecil: nama ditampilkan apa adanya, jadi harus persis
    [InlineData("IDCam Virtual Camera ")]
    [InlineData("")]
    [InlineData(null)]
    public void Friendly_name_must_match_exactly(string? name)
    {
        var location = Good(User, RegistryView.Registry64, Expected64) with { InstanceFriendlyName = name };
        Assert.Equal(RegistrationProblem.FriendlyNameWrong, Diagnose(new[] { location }));
    }

    [Theory]
    [InlineData("{A823F096-A222-480E-8BC7-E4A1C12659DC}")]   // CLSID lama
    [InlineData("{00000000-0000-0000-0000-000000000000}")]
    [InlineData("")]
    [InlineData(null)]
    public void Wrong_instance_clsid_is_unhealthy(string? clsid)
    {
        var location = Good(User, RegistryView.Registry64, Expected64) with { InstanceClsid = clsid };
        Assert.Equal(RegistrationProblem.InstanceClsidWrong, Diagnose(new[] { location }));
    }

    [Fact]
    public void Missing_inprocserver32_is_unhealthy()
    {
        var location = new RegisteredLocation(User, RegistryView.Registry64, ServerPath: null, InstanceKeyPresent: true, RegistrationRules.ExpectedClsid, RegistrationRules.ExpectedFriendlyName);
        Assert.Equal(RegistrationProblem.ServerKeyMissing, Diagnose(new[] { location }));
    }

    [Fact]
    public void Missing_instance_key_is_unhealthy()
    {
        var location = new RegisteredLocation(User, RegistryView.Registry64, Expected64, InstanceKeyPresent: false);
        Assert.Equal(RegistrationProblem.InstanceKeyMissing, Diagnose(new[] { location }));
    }

    [Fact]
    public void Nothing_registered_in_the_view_is_unhealthy()
    {
        Assert.Equal(RegistrationProblem.NotRegistered, Diagnose(Array.Empty<RegisteredLocation>()));
        // Terdaftar hanya di tampilan lain.
        Assert.Equal(RegistrationProblem.NotRegistered, Diagnose(new[] { Good(User, RegistryView.Registry32, Expected86) }));
    }

    [Fact]
    public void Server_pointing_to_a_previous_staged_version_is_unhealthy()
    {
        Assert.Equal(RegistrationProblem.ServerPathMismatch, Diagnose(new[] { Good(User, RegistryView.Registry64, Old64) }));
    }

    [Fact]
    public void Expected_dll_missing_on_disk_is_unhealthy()
    {
        var problems = Diagnose(new[] { Good(User, RegistryView.Registry64, Expected64) }, exists: _ => false);
        Assert.Equal(RegistrationProblem.DllFileMissing, problems);
    }

    [Fact]
    public void Several_problems_are_reported_together()
    {
        var location = new RegisteredLocation(User, RegistryView.Registry64, Old64, InstanceKeyPresent: true, "{00000000-0000-0000-0000-000000000000}", "X");
        var problems = Diagnose(new[] { location }, exists: Exists);
        Assert.True(problems.HasFlag(RegistrationProblem.ServerPathMismatch));
        Assert.True(problems.HasFlag(RegistrationProblem.InstanceClsidWrong));
        Assert.True(problems.HasFlag(RegistrationProblem.FriendlyNameWrong));
    }

    // ---- Dua hive, registrasi lama dan baru bersamaan ----

    [Fact]
    public void Broken_hkcu_instance_hides_a_correct_hklm_instance()
    {
        // Tampilan HKCR gabungan memakai entri HKCU: nama yang salah di HKCU menutupi nama benar di HKLM.
        var all = new[]
        {
            Good(Machine, RegistryView.Registry64, Expected64),
            Good(User, RegistryView.Registry64, Expected64) with { InstanceFriendlyName = "Salah" },
        };
        Assert.Equal(RegistrationProblem.FriendlyNameWrong, Diagnose(all));
    }

    [Fact]
    public void Hkcu_server_pointing_to_old_dll_hides_a_correct_hklm_server()
    {
        var all = new[] { Good(Machine, RegistryView.Registry64, Expected64), Good(User, RegistryView.Registry64, Old64) };
        Assert.Equal(RegistrationProblem.ServerPathMismatch, Diagnose(all));
    }

    [Fact]
    public void Old_hklm_registration_shadowed_by_new_correct_hkcu_is_healthy_and_listed_as_stale()
    {
        var all = new[]
        {
            Good(Machine, RegistryView.Registry64, Old64),   // lama, berkasnya sudah hilang
            Good(User, RegistryView.Registry64, Expected64), // baru
        };
        Assert.Equal(RegistrationProblem.None, Diagnose(all, exists: Exists));

        var stale = RegistrationRules.Stale(all, view => view == "x64" ? Expected64 : null, Exists);
        var only = Assert.Single(stale);
        Assert.Equal(Machine, only.Hive);
        Assert.Equal(Old64, only.ServerPath);
    }

    [Fact]
    public void Old_and_new_in_the_same_hive_resolve_to_the_new_path()
    {
        // Hanya satu nilai InprocServer32 per hive/tampilan: yang baru menimpa yang lama, jadi tidak ada kondisi "dua server" dalam satu hive.
        var all = new[] { Good(User, RegistryView.Registry64, Expected64) };
        Assert.Equal(Expected64, RegistrationRules.Effective(all, RegistryView.Registry64)!.ServerPath);
    }

    [Fact]
    public void Stale_lists_missing_targets_unexpected_targets_and_orphans()
    {
        var all = new[]
        {
            Good(User, RegistryView.Registry64, Expected64),                                                                                   // sehat
            Good(Machine, RegistryView.Registry64, Legacy),                                                                                    // berkas hilang
            new RegisteredLocation(Machine, RegistryView.Registry32, null, InstanceKeyPresent: true),                                          // entri perangkat yatim
            new RegisteredLocation(User, RegistryView.Registry32, null, InstanceKeyPresent: false, FilterMapperDataPresent: true),              // data pemeta filter yatim
        };
        var stale = RegistrationRules.Stale(all, view => view == "x64" ? Expected64 : null, Exists);
        Assert.Equal(3, stale.Count);
        Assert.DoesNotContain(stale, l => l.Hive == User && l.ServerPath == Expected64);
    }

    // ---- x64 dan x86 ----

    [Fact]
    public void Both_views_healthy_in_the_same_hive_is_healthy()
    {
        var all = new[] { Good(User, RegistryView.Registry64, Expected64), Good(User, RegistryView.Registry32, Expected86) };
        Assert.True(RegistrationRules.Evaluate(all, Both(), _ => true).IsHealthy);
    }

    [Fact]
    public void One_unhealthy_view_makes_the_whole_registration_unhealthy()
    {
        var all = new[]
        {
            Good(User, RegistryView.Registry64, Expected64),
            Good(User, RegistryView.Registry32, Expected86) with { InstanceFriendlyName = "Salah" },
        };
        var report = RegistrationRules.Evaluate(all, Both(), _ => true);
        Assert.False(report.IsHealthy);
        Assert.Equal(RegistrationProblem.None, report.Views[RegistryView.Registry64]);
        Assert.Equal(RegistrationProblem.FriendlyNameWrong, report.Views[RegistryView.Registry32]);
        Assert.Contains("x86", report.Describe());
    }

    [Fact]
    public void Missing_x86_registration_is_unhealthy_when_the_bundle_ships_x86()
    {
        var all = new[] { Good(User, RegistryView.Registry64, Expected64) };
        var report = RegistrationRules.Evaluate(all, Both(), _ => true);
        Assert.False(report.IsHealthy);
        Assert.Equal(RegistrationProblem.NotRegistered, report.Views[RegistryView.Registry32]);
    }

    [Fact]
    public void Views_served_by_different_hives_are_inconsistent()
    {
        // x64 dari HKCU dan x86 dari HKLM: masing-masing benar, tetapi sebagian proses akan melihat konfigurasi berbeda (mis. proses elevated).
        var all = new[] { Good(User, RegistryView.Registry64, Expected64), Good(Machine, RegistryView.Registry32, Expected86) };
        var report = RegistrationRules.Evaluate(all, Both(), _ => true);
        Assert.False(report.IsHealthy);
        Assert.Equal(RegistrationProblem.HiveMismatchAcrossViews, report.Cross);
    }

    [Fact]
    public void A_single_view_bundle_needs_no_cross_view_consistency()
    {
        var all = new[] { Good(Machine, RegistryView.Registry32, Expected86) };
        var report = RegistrationRules.Evaluate(all, new[] { new ViewExpectation(RegistryView.Registry32, Expected86) }, _ => true);
        Assert.True(report.IsHealthy);
    }

    [Fact]
    public void Wrapper_is_healthy_matches_diagnose()
    {
        var all = new[] { Good(User, RegistryView.Registry64, Expected64) };
        Assert.True(RegistrationRules.IsHealthy(all, RegistryView.Registry64, Expected64, _ => true));
        Assert.False(RegistrationRules.IsHealthy(all, RegistryView.Registry64, Old64, _ => true));
    }

    [Fact]
    public void Path_comparison_ignores_case_quotes_and_environment_variables()
    {
        Assert.True(RegistrationRules.SamePath("\"" + Expected64.ToUpperInvariant() + "\"", Expected64));
        Assert.True(RegistrationRules.SamePath(@"%SystemRoot%\System32\x.dll", Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32", "x.dll")));
        Assert.False(RegistrationRules.SamePath(Expected64, Old64));
    }
}
