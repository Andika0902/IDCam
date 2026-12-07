using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using IDCam.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace IDCam.VirtualCamera;

public enum DriverState
{
    /// <summary>vcam\x64\idcam_vcam.dll tidak ada di samping IDCam.exe (jalankan scripts\build-vcam.ps1 lalu build ulang).</summary>
    FilesMissing,
    NotRegistered,
    Registered
}

/// <summary>Hasil pemasangan. <see cref="Detail"/> adalah keterangan teknis untuk log, bukan untuk pengguna.</summary>
public sealed record DriverResult(bool Success, string Detail);

/// <summary>Pemasangan filter DirectShow. Instalasi di Program Files memakai HKLM dari DLL terlindungi; mode portable memakai HKCU dan staging pengguna.</summary>
public interface IVirtualCameraDriver
{
    DriverState Check();
    Task<DriverResult> InstallAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Memastikan registrasi pada cakupan instalasi tanpa meminta administrator (aman dipanggil saat aplikasi dibuka).
    /// Pada instalasi Program Files, bila HKLM belum siap, pengguna diarahkan ke InstallAsync agar UAC diminta secara eksplisit.
    /// </summary>
    Task<DriverResult> EnsureRegisteredAsync(CancellationToken cancellationToken = default);

    Task<DriverResult> UninstallAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Instalasi di Program Files mendaftarkan DLL bundel langsung ke HKLM melalui UAC. DLL yang dimuat oleh proses elevated
/// karena itu berasal dari direktori instalasi terlindungi, bukan dari LocalAppData.
/// Mode portable menyalin DLL ke staging LocalAppData dan hanya mendaftarkannya ke HKCU; mode ini tidak pernah mencoba HKLM.
///
/// Status dan pelepasan didasarkan pada registri aktual. Hanya CLSID dan entri perangkat milik IDCam yang disentuh.
/// </summary>
public sealed class VirtualCameraDriver : IVirtualCameraDriver
{
    private const string DllName = "idcam_vcam.dll";
    private static readonly TimeSpan RegisterTimeout = TimeSpan.FromSeconds(30);

    private readonly string _bundleDirectory;
    private readonly string _stagingRoot;
    private readonly ILogger<VirtualCameraDriver> _logger;
    private readonly IRegistrationStore _store;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string?> _readInstallerDirectory;

    public VirtualCameraDriver(AppPaths paths, ILogger<VirtualCameraDriver> logger)
        : this(Path.Combine(AppContext.BaseDirectory, "vcam"), Path.Combine(paths.Root, "vcam"), logger) { }

    /// <summary>Konstruktor untuk tes: <paramref name="store"/> dan <paramref name="fileExists"/> dapat diganti agar tidak menyentuh registri/disk sungguhan.</summary>
    internal VirtualCameraDriver(string bundleDirectory, string stagingRoot, ILogger<VirtualCameraDriver> logger, IRegistrationStore? store = null, Func<string, bool>? fileExists = null, Func<string?>? readInstallerDirectory = null)
    {
        _readInstallerDirectory = readInstallerDirectory ?? InstallerLocation.ReadInstallDirectory;
        _bundleDirectory = bundleDirectory;
        _stagingRoot = stagingRoot;
        _logger = logger;
        _fileExists = fileExists ?? File.Exists;
        _store = store ?? new RegistryRegistrationStore(logger, async (file, args, ct) => (await RunAsync(file, args, elevated: true, ct).ConfigureAwait(false)).Note);
    }

    private string BundledPath(string arch) => Path.Combine(_bundleDirectory, arch, DllName);

    private bool HasX64 => Environment.Is64BitOperatingSystem && File.Exists(BundledPath("x64"));
    private bool HasX86 => File.Exists(BundledPath("x86"));

    // Registrasi HKLM hanya boleh menunjuk ke direktori instalasi yang terlindungi. Dua kasus yang diterima:
    // (1) di bawah Program Files, atau (2) instalasi dari IDCam-Setup.exe di lokasi pilihan pengguna (drive/folder apa pun):
    // installer menulis HKLM\SOFTWARE\IDCam\InstallDir (hanya administrator yang dapat menulis) dan mengunci ACL folder instalasi.
    // Untuk aplikasi portable (mis. Desktop/Downloads), gunakan HKCU saja.
    private bool IsMachineInstallLocation => IsUnderProgramFiles(_bundleDirectory) || IsInstallerManaged(_bundleDirectory, _readInstallerDirectory);

    /// <summary>True bila <paramref name="bundleDirectory"/> berada di dalam folder yang dicatat installer di HKLM.</summary>
    internal static bool IsInstallerManaged(string bundleDirectory, Func<string?> readInstallerDirectory)
    {
        try
        {
            var installDir = readInstallerDirectory();
            if (string.IsNullOrWhiteSpace(installDir) || !Path.IsPathRooted(installDir)) return false;
            var root = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(bundleDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsUnderProgramFiles(string directory)
    {
        static bool IsWithin(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            return IsWithin(directory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
                   IsWithin(directory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public DriverState Check()
    {
        if (!HasX64 && !HasX86) return DriverState.FilesMissing;

        if (IsMachineInstallLocation)
        {
            var snapshot = _store.Read();
            var report = EvaluateMachineBundle(snapshot.Locations);
            var hasUserOverride = snapshot.Locations.Any(l => l.Hive == RegistrationHive.CurrentUser);
            if (snapshot.Complete && report.IsHealthy && !hasUserOverride) return DriverState.Registered;
            _logger.LogDebug("Registrasi kamera virtual machine-wide belum sehat: {Report}; HKCU override={HasUserOverride}; registry complete={Complete}",
                report.Describe(), hasUserOverride, snapshot.Complete);
            return DriverState.NotRegistered;
        }

        var hash = ContentHash();
        if (hash is null) return DriverState.FilesMissing;
        var userReport = Evaluate(hash);
        if (userReport.IsHealthy) return DriverState.Registered;
        _logger.LogDebug("Registrasi kamera virtual portable belum sehat: {Report}", userReport.Describe());
        return DriverState.NotRegistered;
    }

    private RegistrationReport EvaluateMachineBundle(IEnumerable<RegisteredLocation> registrations)
    {
        var machine = registrations.Where(l => l.Hive == RegistrationHive.LocalMachine).ToList();
        var expectations = new List<ViewExpectation>();
        if (HasX64) expectations.Add(new ViewExpectation(RegistryView.Registry64, BundledPath("x64")));
        if (HasX86) expectations.Add(new ViewExpectation(RegistryView.Registry32, BundledPath("x86")));
        return RegistrationRules.Evaluate(machine, expectations, _fileExists);
    }

    internal RegistrationReport Evaluate(string hash)
    {
        var expectations = new List<ViewExpectation>();
        if (HasX64) expectations.Add(new ViewExpectation(RegistryView.Registry64, StagedPath(hash, "x64")));
        if (HasX86) expectations.Add(new ViewExpectation(RegistryView.Registry32, StagedPath(hash, "x86")));
        return RegistrationRules.Evaluate(ReadRegistrations(), expectations, _fileExists);
    }

    public async Task<DriverResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!HasX64 && !HasX86)
            return new DriverResult(false, $"Berkas {DllName} tidak ditemukan di {_bundleDirectory}.");

        if (IsMachineInstallLocation)
        {
            // DLL yang dimuat elevated harus berasal dari Program Files, bukan dari LocalAppData.
            var machine = await RegisterMachineBundleAsync(cancellationToken).ConfigureAwait(false);
            var machineSnapshot = _store.Read();
            var report = EvaluateMachineBundle(machineSnapshot.Locations);
            if (!machineSnapshot.Complete || !report.IsHealthy)
                return new DriverResult(false, $"Registrasi semua pengguna: {machine.Note}; registri: {report.Describe()}");

            // HKCU mempunyai prioritas atas HKLM di HKCR. Hapus override IDCam milik pengguna ini
            // setelah HKLM diverifikasi, supaya OBS biasa dan OBS elevated melihat kelas yang sama.
            var user = machineSnapshot.Locations.Where(l => l.Hive == RegistrationHive.CurrentUser).ToList();
            if (user.Count > 0)
            {
                var removed = DeleteKeysDirect(user);
                _logger.LogInformation("Override registrasi HKCU IDCam dibersihkan setelah instalasi machine-wide: {Detail}", removed);
                var afterCleanup = _store.Read();
                var remainingUser = afterCleanup.Locations.Where(l => l.Hive == RegistrationHive.CurrentUser).ToList();
                if (!afterCleanup.Complete || remainingUser.Count > 0)
                    return new DriverResult(false, $"HKLM berhasil didaftarkan, tetapi override HKCU IDCam tidak dapat dibersihkan: {Describe(remainingUser)}");
            }

            return new DriverResult(true, machine.Note);
        }

        // Portable: HKCU saja. Jangan pernah mengangkat DLL dari LocalAppData ke proses elevated.
        var (hash, failure) = TryStage();
        if (hash is null) return new DriverResult(false, failure!);

        var perUser = await RegisterPerUserAsync(hash, cancellationToken).ConfigureAwait(false);
        var reportUser = Evaluate(hash);
        if (!reportUser.IsHealthy)
            return new DriverResult(false, $"Registrasi per pengguna: {perUser.Note}; registri: {reportUser.Describe()}");

        CleanOldVersions(hash);
        return new DriverResult(true, perUser.Note);
    }

    public async Task<DriverResult> EnsureRegisteredAsync(CancellationToken cancellationToken = default)
    {
        var state = Check();
        if (state == DriverState.Registered) return new DriverResult(true, "sudah terdaftar");
        if (state == DriverState.FilesMissing) return new DriverResult(false, $"Berkas {DllName} tidak ditemukan di {_bundleDirectory}.");

        if (IsMachineInstallLocation)
            return new DriverResult(false, "registrasi semua pengguna belum tersedia; gunakan tombol Pasang Driver agar registrasi HKLM dilakukan dengan UAC.");

        var (hash, failure) = TryStage();
        if (hash is null) return new DriverResult(false, failure!);

        var perUser = await RegisterPerUserAsync(hash, cancellationToken).ConfigureAwait(false);
        var report = Evaluate(hash);
        if (!report.IsHealthy)
            return new DriverResult(false, $"Registrasi per pengguna: {perUser.Note}; registri: {report.Describe()}");

        CleanOldVersions(hash);
        return new DriverResult(true, perUser.Note);
    }

    public async Task<DriverResult> UninstallAsync(CancellationToken cancellationToken = default)
    {
        // Tidak bergantung pada DLL bawaan atau hash saat ini: yang dilepas adalah apa pun yang terdaftar untuk CLSID IDCam di HKCU dan HKLM,
        // tampilan x64 dan x86, termasuk yang menunjuk ke DLL yang sudah hilang. Dihapus: entri perangkat, kunci CLSID, dan data pemeta filter
        // (semuanya dinamai CLSID IDCam). Kunci atau CLSID lain tidak pernah disentuh.
        var first = _store.Read();
        if (first.Locations.Count == 0)
            return first.Complete ? new DriverResult(true, "tidak ada pendaftaran IDCam di registri") : new DriverResult(false, "registri tidak dapat dibaca sepenuhnya; pelepasan tidak dapat diverifikasi");

        var notes = new List<string>();
        var user = first.Locations.Where(l => l.Hive == RegistrationHive.CurrentUser).ToList();
        if (user.Count > 0) notes.Add("HKCU: " + _store.DeleteCurrentUser(user));

        var machine = first.Locations.Where(l => l.Hive == RegistrationHive.LocalMachine).ToList();
        if (machine.Count > 0) notes.Add("HKLM: " + await _store.DeleteMachineAsync(machine, cancellationToken).ConfigureAwait(false));

        // Keberhasilan dinilai dari pembacaan ulang, bukan dari kode keluar proses.
        var after = _store.Read();
        var clean = after.Complete && after.Locations.Count == 0;
        if (clean) CleanOldVersions(currentHash: string.Empty);
        else _logger.LogWarning("Pendaftaran IDCam masih tersisa atau tidak terverifikasi setelah pelepasan: {Remaining}", after.Locations.Count > 0 ? Describe(after.Locations) : "registri tidak terbaca sepenuhnya");
        var tail = clean ? string.Empty : "; tersisa: " + (after.Locations.Count > 0 ? Describe(after.Locations) : "registri tidak terbaca sepenuhnya");
        return new DriverResult(clean, string.Join("; ", notes) + tail);
    }

    // ---- Penyalinan ----

    internal string StagedPath(string hash, string arch) => Path.Combine(_stagingRoot, hash, arch, DllName);

    private (string? Hash, string? Failure) TryStage()
    {
        if (!HasX64 && !HasX86) return (null, $"Berkas {DllName} tidak ditemukan di {_bundleDirectory}.");
        try
        {
            var hash = ContentHash() ?? throw new FileNotFoundException(DllName);
            Stage(hash);
            return (hash, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"Gagal menyalin berkas driver: {ex.Message}");
        }
    }

    /// <summary>Hash gabungan isi DLL yang ada; berubah bila DLL diperbarui. Null bila tidak ada DLL yang bisa dibaca.</summary>
    internal string? ContentHash()
    {
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var any = false;
            foreach (var arch in new[] { "x64", "x86" })
            {
                var path = BundledPath(arch);
                if (!File.Exists(path)) continue;
                sha.AppendData(File.ReadAllBytes(path));
                any = true;
            }
            return any ? Convert.ToHexString(sha.GetHashAndReset())[..12].ToLowerInvariant() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Berkas driver tidak dapat dibaca.");
            return null;
        }
    }

    private void Stage(string hash)
    {
        foreach (var arch in new[] { "x64", "x86" })
        {
            var source = BundledPath(arch);
            if (!File.Exists(source)) continue;
            var target = StagedPath(hash, arch);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target) || new FileInfo(target).Length != new FileInfo(source).Length) File.Copy(source, target, overwrite: true);
        }
        GrantAppPackageRead(Path.Combine(_stagingRoot, hash));
    }

    /// <summary>
    /// Memberi "ALL APPLICATION PACKAGES" hak baca dan eksekusi pada folder DLL, supaya proses ber-sandbox (peramban, aplikasi Store) bisa memuatnya.
    /// Upaya terbaik: gagal hanya dicatat.
    /// </summary>
    private void GrantAppPackageRead(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            var security = info.GetAccessControl();
            var appPackages = new SecurityIdentifier("S-1-15-2-1");
            security.AddAccessRule(new FileSystemAccessRule(appPackages, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Hak baca untuk paket aplikasi pada folder driver tidak dapat diatur.");
        }
    }

    private void CleanOldVersions(string currentHash)
    {
        try
        {
            if (!Directory.Exists(_stagingRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(_stagingRoot))
            {
                if (currentHash.Length > 0 && string.Equals(Path.GetFileName(directory), currentHash, StringComparison.OrdinalIgnoreCase)) continue;

                // Registrasi COM machine-wide dapat tetap menunjuk ke DLL lama meskipun
                // pengguna saat ini sudah memiliki registrasi HKCU versi baru. Jangan
                // menghapus direktori yang masih direferensikan oleh hive/view mana pun.
                if (IsDirectoryReferencedByRegistration(directory)) continue;

                try { Directory.Delete(directory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Direktori driver lama masih digunakan: {Directory}", directory);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Pembersihan versi driver lama dilewati.");
        }
    }

    private bool IsDirectoryReferencedByRegistration(string directory)
    {
        string normalizedDirectory;
        try { normalizedDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return true; }

        // Jika ada hive/tampilan yang tidak terbaca, jangan menganggap direktori aman dihapus.
        var snapshot = _store.Read();
        if (!snapshot.Complete) return true;
        foreach (var location in snapshot.Locations)
        {
            if (string.IsNullOrWhiteSpace(location.ServerPath)) continue;
            if (RegistrationRules.Normalize(location.ServerPath).StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ---- Registri ----

    /// <summary>Semua tempat IDCam terdaftar (HKCU/HKLM x tampilan 64/32 bit). Hanya CLSID dan entri perangkat IDCam yang dibaca.</summary>
    internal IReadOnlyList<RegisteredLocation> ReadRegistrations() => _store.Read().Locations;

    private static string Describe(IEnumerable<RegisteredLocation> locations) =>
        string.Join(", ", locations.Select(l => $"{(l.Hive == RegistrationHive.CurrentUser ? "HKCU" : "HKLM")}/{RegistrationRules.ViewKey(l.View)}={l.ServerPath ?? "(tanpa InprocServer32)"}"));

    private string DeleteKeysDirect(IReadOnlyList<RegisteredLocation> locations) => _store.DeleteCurrentUser(locations);

    // ---- regsvr32 ----

    private sealed record RunOutcome(bool Ok, string Note);

    private async Task<RunOutcome> RegisterPerUserAsync(string hash, CancellationToken ct)
    {
        var notes = new List<string>();
        var ok = true;
        if (HasX64)
        {
            var r = await RunRegsvrAsync(Regsvr32Path(x64: true), StagedPath(hash, "x64"), machine: false, elevated: false, ct).ConfigureAwait(false);
            notes.Add("x64: " + r.Note);
            ok &= r.Ok;
        }
        if (HasX86)
        {
            var r = await RunRegsvrAsync(Regsvr32Path(x64: false), StagedPath(hash, "x86"), machine: false, elevated: false, ct).ConfigureAwait(false);
            notes.Add("x86: " + r.Note);
            ok &= r.Ok;
        }
        return new RunOutcome(ok, string.Join(", ", notes));
    }

    private Task<RunOutcome> RegisterMachineBundleAsync(CancellationToken ct)
    {
        // Satu proses elevated untuk kedua arsitektur agar pengguna hanya melihat satu prompt UAC.
        // EncodedCommand menghindari masalah quoting/command injection dari jalur instalasi.
        var script = new StringBuilder("$ErrorActionPreference = 'Stop'\ntrap { Write-Error $_; exit 1 }\n");
        if (HasX64)
            AppendMachineRegistration(script, Regsvr32Path(x64: true), BundledPath("x64"), "Registry64");
        if (HasX86)
            AppendMachineRegistration(script, Regsvr32Path(x64: false), BundledPath("x86"), "Registry32");
        script.Append("exit 0\n");

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script.ToString()));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var powershell = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        var arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
        return RunAsync(powershell, arguments, elevated: true, ct);
    }

    private static void AppendMachineRegistration(StringBuilder script, string regsvr, string dll, string registryView)
    {
        static string QuotePowerShell(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

        // Jalankan DllInstall pada proses dengan bitness yang tepat, lalu verifikasi hasilnya dari hive/view HKLM
        // secara eksplisit. Exit code regsvr32 saja tidak cukup: versi lama pernah melaporkan sukses tanpa registrasi efektif.
        var clsid = RegistrationRules.ExpectedClsid;
        var category = RegistrationKeys.VideoInputCategory;
        var view = registryView == "Registry64" ? "Registry64" : "Registry32";
        script.Append("$regsvr = ").Append(QuotePowerShell(regsvr)).Append('\n')
            .Append("$dll = ").Append(QuotePowerShell(dll)).Append('\n')
            .Append("if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw ('DLL tidak ditemukan: ' + $dll) }\n")
            .Append("& $regsvr /s /n /i:machine $dll\n")
            .Append("$regsvrExit = $LASTEXITCODE\n")
            .Append("if ($regsvrExit -ne 0) { throw ('regsvr32 gagal (' + $regsvrExit + '): ' + $dll) }\n")
            .Append("$base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::")
            .Append(view).Append(")\n")
            .Append("try {\n")
            .Append("  $server = $base.OpenSubKey('Software\\Classes\\CLSID\\").Append(clsid).Append("\\InprocServer32')\n")
            .Append("  $instance = $base.OpenSubKey('Software\\Classes\\CLSID\\").Append(category).Append("\\Instance\\").Append(clsid).Append("')\n")
            .Append("  if ($null -eq $server -or $null -eq $instance) { throw 'Kunci COM/DirectShow HKLM tidak lengkap' }\n")
            .Append("  $registeredPath = [string]$server.GetValue('')\n")
            .Append("  $registeredClsid = [string]$instance.GetValue('CLSID')\n")
            .Append("  $threadingModel = [string]$server.GetValue('ThreadingModel')\n")
            .Append("  $friendlyName = [string]$instance.GetValue('FriendlyName')\n")
            .Append("  if ([IO.Path]::GetFullPath($registeredPath) -ne [IO.Path]::GetFullPath($dll)) { throw ('InprocServer32 menunjuk ke lokasi salah: ' + $registeredPath) }\n")
            .Append("  if ($threadingModel -ne 'Both') { throw ('ThreadingModel tidak valid: ' + $threadingModel) }\n")
            .Append("  if ($registeredClsid -ne '").Append(clsid).Append("' -or $friendlyName -ne 'IDCam Virtual Camera') { throw 'Entri DirectShow HKLM tidak valid' }\n")
            .Append("} finally { if ($null -ne $server) { $server.Dispose() }; if ($null -ne $instance) { $instance.Dispose() }; $base.Dispose() }\n");
    }

    private static string Regsvr32Path(bool x64)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Environment.Is64BitOperatingSystem) return Path.Combine(windows, "System32", "regsvr32.exe");
        if (x64) return Path.Combine(windows, Environment.Is64BitProcess ? "System32" : "Sysnative", "regsvr32.exe");
        return Path.Combine(windows, "SysWOW64", "regsvr32.exe");
    }

    private Task<RunOutcome> RunRegsvrAsync(string regsvr, string dll, bool machine, bool elevated, CancellationToken ct)
    {
        var args = "/s" + (machine ? " /n /i:machine" : string.Empty) + $" \"{dll}\"";
        return RunAsync(regsvr, args, elevated, ct);
    }

    private async Task<RunOutcome> RunAsync(string fileName, string args, bool elevated, CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName, args) { CreateNoWindow = true };
        if (elevated)
        {
            info.UseShellExecute = true;
            info.Verb = "runas";
            info.WindowStyle = ProcessWindowStyle.Hidden;
        }
        else
        {
            info.UseShellExecute = false;
        }

        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException($"{Path.GetFileName(fileName)} tidak dapat dijalankan.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RegisterTimeout);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                ct.ThrowIfCancellationRequested();
                return new RunOutcome(false, "waktu habis");
            }
            if (process.ExitCode == 0) _logger.LogInformation("{File} {Args} selesai dengan kode 0.", Path.GetFileName(fileName), args);
            else _logger.LogWarning("{File} {Args} selesai dengan kode {Code}.", Path.GetFileName(fileName), args, process.ExitCode);
            return new RunOutcome(process.ExitCode == 0, $"kode {process.ExitCode}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new RunOutcome(false, "UAC dibatalkan");
        }
        catch (Win32Exception ex)
        {
            _logger.LogWarning(ex, "{File} gagal dijalankan.", Path.GetFileName(fileName));
            return new RunOutcome(false, "gagal dijalankan: " + ex.Message);
        }
    }
}
