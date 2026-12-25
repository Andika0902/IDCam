namespace IDCam.App.Services;

public sealed record UpdateRelease(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string? ReleaseNotes,
    Uri? InstallerUri,
    Uri? ChecksumUri,
    string? InstallerSha256);

public interface IUpdateService
{
    Task<UpdateRelease> GetLatestAsync(CancellationToken cancellationToken);
    Task<string> DownloadAndVerifyInstallerAsync(UpdateRelease release, CancellationToken cancellationToken);
}
