using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using IDCam.Infrastructure;

namespace IDCam.App.Services;

/// <summary>Reads public GitHub release metadata and verifies the installer against its published SHA-256 sidecar.</summary>
public sealed class GitHubUpdateService : IUpdateService, IDisposable
{
    private const string Repository = "Andika0902/IDCam";
    private const long MaximumInstallerBytes = 512L * 1024 * 1024;
    private static readonly Uri LatestReleaseUri = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private readonly HttpClient _http;
    private readonly AppPaths _paths;

    public GitHubUpdateService(AppPaths paths)
    {
        _paths = paths;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IDCam", "0.2.1"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<UpdateRelease> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(LatestReleaseUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = json.RootElement;
        var tag = RequiredString(root, "tag_name");
        var versionText = tag.TrimStart('v', 'V');
        if (!Version.TryParse(versionText, out var version))
            throw new InvalidDataException($"Tag rilis GitHub tidak memiliki versi yang valid: {tag}");

        var releaseUrl = RequiredString(root, "html_url");
        if (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out var releasePage) || releasePage.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(releasePage.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("URL halaman rilis GitHub tidak valid.");
        var releaseNotes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null;
        Uri? installer = null;
        Uri? checksum = null;
        string? installerSha256 = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = RequiredString(asset, "name");
                if (!asset.TryGetProperty("browser_download_url", out var download) || download.ValueKind != JsonValueKind.String ||
                    !Uri.TryCreate(download.GetString(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.Equals(name, "IDCam-Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    installer = uri;
                    if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String)
                    {
                        var value = digest.GetString();
                        if (value is not null && value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && value.Length == 71 && value.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
                            installerSha256 = value[7..];
                    }
                }
                else if (string.Equals(name, "IDCam-Setup.exe.sha256", StringComparison.OrdinalIgnoreCase)) checksum = uri;
            }
        }

        return new UpdateRelease(version, tag, releaseUrl, releaseNotes, installer, checksum, installerSha256);
    }

    public async Task<string> DownloadAndVerifyInstallerAsync(UpdateRelease release, CancellationToken cancellationToken)
    {
        if (release.InstallerUri is null || (release.InstallerSha256 is null && release.ChecksumUri is null))
            throw new InvalidOperationException("Rilis ini belum menyediakan installer dengan checksum SHA-256.");

        var expectedHash = release.InstallerSha256;
        if (expectedHash is null && release.ChecksumUri is not null)
        {
            var checksumText = await _http.GetStringAsync(release.ChecksumUri, cancellationToken).ConfigureAwait(false);
            expectedHash = checksumText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        if (expectedHash is null || expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Checksum SHA-256 pada rilis GitHub tidak valid.");

        var updateDirectory = Path.Combine(_paths.Root, "updates");
        Directory.CreateDirectory(updateDirectory);
        var safeTag = string.Concat(release.TagName.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        var finalPath = Path.Combine(updateDirectory, $"IDCam-Setup-{safeTag}.exe");
        var temporaryPath = finalPath + ".download";
        try
        {
            using var response = await _http.GetAsync(release.InstallerUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumInstallerBytes)
                throw new InvalidDataException("Ukuran installer melebihi batas yang diizinkan.");

            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[128 * 1024];
                long total = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > MaximumInstallerBytes) throw new InvalidDataException("Ukuran installer melebihi batas yang diizinkan.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var downloadedFile = File.OpenRead(temporaryPath);
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(downloadedFile, cancellationToken).ConfigureAwait(false));
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
                throw new InvalidDataException("SHA-256 installer tidak cocok dengan checksum rilis GitHub.");

            File.Move(temporaryPath, finalPath, overwrite: true);
            return finalPath;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
        }
    }

    public void Dispose() => _http.Dispose();

    private static string RequiredString(JsonElement element, string property)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
            return value.GetString()!;
        throw new InvalidDataException($"Metadata rilis GitHub tidak memiliki {property}.");
    }
}
