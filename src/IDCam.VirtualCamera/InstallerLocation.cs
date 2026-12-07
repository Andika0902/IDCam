using Microsoft.Win32;

namespace IDCam.VirtualCamera;

/// <summary>
/// Lokasi instalasi yang dicatat IDCam-Setup.exe di <c>HKLM\SOFTWARE\IDCam</c> (tampilan 64-bit).
/// Nilai ini hanya dapat ditulis administrator, sehingga aman dipakai sebagai bukti bahwa folder
/// instalasi dikelola installer (ACL dikunci) walaupun berada di luar Program Files.
/// </summary>
public static class InstallerLocation
{
    public const string KeyPath = @"SOFTWARE\IDCam";
    public const string InstallDirValueName = "InstallDir";

    public static string? ReadInstallDirectory()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(KeyPath);
            return key?.GetValue(InstallDirValueName) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
