using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Xunit;

namespace IDCam.VirtualCamera.Tests;

/// <summary>
/// Tes logika driver dengan registri palsu (<see cref="IRegistrationStore"/>): tidak menyentuh registri atau registrasi COM sungguhan.
/// Pemasangan nyata lewat regsvr32 (COM, DirectShow, streaming) hanya dapat diuji di Windows dengan scripts\diagnose-vcam.ps1.
/// </summary>
public sealed class VirtualCameraDriverTests : IDisposable
{
    private const RegistrationHive User = RegistrationHive.CurrentUser;
    private const RegistrationHive Machine = RegistrationHive.LocalMachine;
    private const string GoneX64 = @"D:\Projects\IDCam\tools\vcam\x64\IDCamVirtualCamera.dll";
    private const string GoneMf = @"D:\Projects\IDCam\src\IDCam.App\bin\Debug\net10.0-windows\native\x64\IDCamVCamMF.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "idcam-driver-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeStore : IRegistrationStore
    {
        public List<RegisteredLocation> Locations { get; } = new();
        public bool Complete { get; set; } = true;
        public bool CompleteAfterDelete { get; set; } = true;
        public bool DeclineMachineDelete { get; set; }
        public int UserDeletes { get; private set; }
        public int MachineDeletes { get; private set; }

        public RegistrationSnapshot Read() => new(Locations.ToList(), Complete);

        public string DeleteCurrentUser(IReadOnlyList<RegisteredLocation> locations)
        {
            UserDeletes++;
            Locations.RemoveAll(l => l.Hive == User && locations.Any(x => x.View == l.View));
            Complete = CompleteAfterDelete;
            return "ok";
        }

        public Task<string> DeleteMachineAsync(IReadOnlyList<RegisteredLocation> locations, CancellationToken cancellationToken)
        {
            MachineDeletes++;
            if (DeclineMachineDelete) return Task.FromResult("UAC dibatalkan");
            Locations.RemoveAll(l => l.Hive == Machine && locations.Any(x => x.View == l.View));
            Complete = CompleteAfterDelete;
            return Task.FromResult("kode 0");
        }
    }

    private VirtualCameraDriver Create(FakeStore store, bool withBundle)
    {
        var bundle = Path.Combine(_root, "bundle");
        if (withBundle)
        {
            foreach (var arch in new[] { "x64", "x86" })
            {
                Directory.CreateDirectory(Path.Combine(bundle, arch));
                File.WriteAllText(Path.Combine(bundle, arch, "idcam_vcam.dll"), "bukan DLL sungguhan: " + arch);
            }
        }
        return new VirtualCameraDriver(bundle, Path.Combine(_root, "staging"), NullLogger<VirtualCameraDriver>.Instance, store);
    }

    private static RegisteredLocation Good(RegistrationHive hive, RegistryView view, string path) =>
        new(hive, view, path, InstanceKeyPresent: true, RegistrationRules.ExpectedClsid, RegistrationRules.ExpectedFriendlyName);

    /// <summary>Menaruh DLL hasil staging di tempat yang diharapkan driver dan mengembalikan registrasi sehat HKCU untuk kedua tampilan.</summary>
    private static List<RegisteredLocation> Healthy(VirtualCameraDriver driver)
    {
        var hash = driver.ContentHash()!;
        var x64 = driver.StagedPath(hash, "x64");
        var x86 = driver.StagedPath(hash, "x86");
        foreach (var path in new[] { x64, x86 })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "staged");
        }
        return new List<RegisteredLocation> { Good(User, RegistryView.Registry64, x64), Good(User, RegistryView.Registry32, x86) };
    }

    [Fact]
    public void Machine_registration_is_limited_to_program_files()
    {
        if (!OperatingSystem.IsWindows()) return;

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var temp = Path.GetTempPath();
        Assert.True(VirtualCameraDriver.IsUnderProgramFiles(Path.Combine(programFiles, "IDCam", "vcam")));
        Assert.False(VirtualCameraDriver.IsUnderProgramFiles(Path.Combine(temp, "IDCam", "vcam")));
    }

    [Theory]
    [InlineData(@"D:\Apps\IDCam", @"D:\Apps\IDCam\vcam", true)]
    [InlineData(@"D:\Apps\IDCam\", @"d:\apps\idcam\vcam", true)]
    [InlineData(@"D:\Apps\IDCam", @"D:\Apps\IDCamOther\vcam", false)]
    [InlineData(@"D:\Apps\IDCam", @"E:\Apps\IDCam\vcam", false)]
    [InlineData(@"D:\Apps\IDCam", @"C:\Users\x\Downloads\IDCam\vcam", false)]
    [InlineData("", @"D:\Apps\IDCam\vcam", false)]
    [InlineData("relatif\\IDCam", @"D:\Apps\IDCam\vcam", false)]
    public void Installer_managed_location_is_recognised_on_any_drive(string registeredInstallDir, string bundle, bool expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, VirtualCameraDriver.IsInstallerManaged(bundle, () => registeredInstallDir));
    }

    [Fact]
    public void Installer_managed_location_is_false_when_registry_value_is_missing()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(VirtualCameraDriver.IsInstallerManaged(@"D:\Apps\IDCam\vcam", () => null));
    }

    // ---- Check / EnsureRegisteredAsync ----

    [Fact]
    public void Check_is_registered_when_everything_is_correct()
    {
        var store = new FakeStore();
        var driver = Create(store, withBundle: true);
        store.Locations.AddRange(Healthy(driver));
        Assert.Equal(DriverState.Registered, driver.Check());
    }

    [Theory]
    [InlineData("friendly-name")]
    [InlineData("instance-clsid")]
    [InlineData("server-missing")]
    [InlineData("instance-missing")]
    [InlineData("server-path-old")]
    [InlineData("x86-not-registered")]
    [InlineData("hives-differ")]
    public void Check_is_not_registered_for_each_invalid_condition(string condition)
    {
        if (!Environment.Is64BitOperatingSystem) return;   // x64 hanya dinilai di OS 64 bit

        var store = new FakeStore();
        var driver = Create(store, withBundle: true);
        var locations = Healthy(driver);
        var x64 = locations[0];
        var x86 = locations[1];
        switch (condition)
        {
            case "friendly-name": locations[0] = x64 with { InstanceFriendlyName = "Kamera Lain" }; break;
            case "instance-clsid": locations[0] = x64 with { InstanceClsid = "{A823F096-A222-480E-8BC7-E4A1C12659DC}" }; break;
            case "server-missing": locations[1] = x86 with { ServerPath = null }; break;
            case "instance-missing": locations[1] = x86 with { InstanceKeyPresent = false, InstanceClsid = null, InstanceFriendlyName = null }; break;
            case "server-path-old": locations[0] = x64 with { ServerPath = GoneX64 }; break;
            case "x86-not-registered": locations.RemoveAt(1); break;
            case "hives-differ": locations[1] = x86 with { Hive = Machine }; break;
        }
        store.Locations.AddRange(locations);
        Assert.Equal(DriverState.NotRegistered, driver.Check());
    }

    [Fact]
    public void Check_reports_files_missing_without_a_bundle()
    {
        var driver = Create(new FakeStore(), withBundle: false);
        Assert.Equal(DriverState.FilesMissing, driver.Check());
    }

    [Fact]
    public async Task Ensure_does_nothing_when_registration_is_healthy()
    {
        var store = new FakeStore();
        var driver = Create(store, withBundle: true);
        store.Locations.AddRange(Healthy(driver));

        var result = await driver.EnsureRegisteredAsync();

        Assert.True(result.Success);
        Assert.Equal(0, store.UserDeletes + store.MachineDeletes);
    }

    [Fact]
    public async Task Ensure_does_not_treat_a_wrong_friendly_name_or_instance_clsid_as_healthy()
    {
        if (!Environment.Is64BitOperatingSystem) return;

        foreach (var broken in new Func<RegisteredLocation, RegisteredLocation>[]
                 {
                     l => l with { InstanceFriendlyName = "Kamera Lain" },
                     l => l with { InstanceClsid = "{A823F096-A222-480E-8BC7-E4A1C12659DC}" },
                 })
        {
            var store = new FakeStore();
            var driver = Create(store, withBundle: true);
            var locations = Healthy(driver);
            locations[0] = broken(locations[0]);
            store.Locations.AddRange(locations);

            // Memicu regsvr32 /s pada berkas palsu (tanpa efek: bukan DLL). Registri palsu tidak berubah, jadi hasilnya harus tetap gagal dan menyebut penyebabnya.
            var result = await driver.EnsureRegisteredAsync();

            Assert.False(result.Success);
            Assert.Contains("x64", result.Detail);
        }
    }

    [Fact]
    public async Task Ensure_fails_without_files_instead_of_claiming_success()
    {
        var driver = Create(new FakeStore(), withBundle: false);
        var result = await driver.EnsureRegisteredAsync();
        Assert.False(result.Success);
    }

    // ---- UninstallAsync ----

    [Fact]
    public async Task Uninstall_removes_registrations_whose_dll_is_gone_in_every_hive_and_view()
    {
        var store = new FakeStore();
        store.Locations.AddRange(new[]
        {
            Good(User, RegistryView.Registry64, GoneX64),
            Good(User, RegistryView.Registry32, GoneMf) with { FilterMapperDataPresent = true },
            Good(Machine, RegistryView.Registry64, GoneX64),
            new RegisteredLocation(Machine, RegistryView.Registry32, null, InstanceKeyPresent: true),   // entri yatim tanpa server
        });
        var driver = Create(store, withBundle: false);   // tanpa DLL bawaan: pelepasan tidak boleh bergantung padanya

        var result = await driver.UninstallAsync();

        Assert.True(result.Success, result.Detail);
        Assert.Empty(store.Locations);
        Assert.Equal(1, store.UserDeletes);
        Assert.Equal(1, store.MachineDeletes);
    }

    [Fact]
    public async Task Uninstall_only_touches_hkcu_when_nothing_is_registered_machine_wide()
    {
        var store = new FakeStore();
        store.Locations.Add(Good(User, RegistryView.Registry64, GoneX64));
        var driver = Create(store, withBundle: false);

        var result = await driver.UninstallAsync();

        Assert.True(result.Success);
        Assert.Equal(0, store.MachineDeletes);   // tidak ada permintaan UAC bila HKLM bersih
    }

    [Fact]
    public async Task Uninstall_fails_and_reports_what_remains_when_machine_removal_is_declined()
    {
        var store = new FakeStore { DeclineMachineDelete = true };
        store.Locations.AddRange(new[] { Good(User, RegistryView.Registry64, GoneX64), Good(Machine, RegistryView.Registry64, GoneX64) });
        var driver = Create(store, withBundle: false);

        var result = await driver.UninstallAsync();

        Assert.False(result.Success);
        Assert.Contains("HKLM", result.Detail);
        var remaining = Assert.Single(store.Locations);
        Assert.Equal(Machine, remaining.Hive);
    }

    [Fact]
    public async Task Uninstall_with_nothing_registered_succeeds()
    {
        var driver = Create(new FakeStore(), withBundle: false);
        Assert.True((await driver.UninstallAsync()).Success);
    }

    [Fact]
    public async Task Uninstall_does_not_claim_success_when_the_registry_cannot_be_fully_read()
    {
        var unreadable = new FakeStore { Complete = false };
        Assert.False((await Create(unreadable, withBundle: false).UninstallAsync()).Success);

        // Terbaca lengkap sebelum penghapusan, tetapi pembacaan ulang tidak lengkap: keberhasilan tidak dapat diverifikasi.
        var afterDelete = new FakeStore { CompleteAfterDelete = false };
        afterDelete.Locations.Add(Good(User, RegistryView.Registry64, GoneX64));
        Assert.False((await Create(afterDelete, withBundle: false).UninstallAsync()).Success);
    }
}
