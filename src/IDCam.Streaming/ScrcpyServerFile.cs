using System.Security.Cryptography;

namespace IDCam.Streaming;

public interface IScrcpyServerFile
{
    /// <summary>Path berkas server yang SHA-256-nya cocok dengan versi terpin. Dihitung ulang setiap kali sebelum dikirim ke ponsel.</summary>
    Task<string> ResolveVerifiedAsync(CancellationToken cancellationToken);
}

public sealed class ScrcpyServerFile : IScrcpyServerFile
{
    private readonly string _baseDirectory;

    public ScrcpyServerFile() : this(AppContext.BaseDirectory) { }

    internal ScrcpyServerFile(string baseDirectory) => _baseDirectory = baseDirectory;

    public async Task<string> ResolveVerifiedAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(_baseDirectory, "tools", "scrcpy", ScrcpyConstants.ServerFileName);
        if (!File.Exists(path))
            throw new StreamingException(StreamFailure.ServerFileMissing,
                $"Berkas server kamera tidak ditemukan. Letakkan {ScrcpyConstants.ServerFileName} di folder tools\\scrcpy di samping IDCam.exe.");

        string actual;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StreamingException(StreamFailure.ServerFileMissing, "Berkas server kamera tidak dapat dibaca.", ex);
        }

        if (!string.Equals(actual, ScrcpyConstants.ServerSha256, StringComparison.OrdinalIgnoreCase))
            throw new StreamingException(StreamFailure.ServerFileCorrupt,
                "Berkas server kamera tidak cocok dengan versi yang diharapkan (checksum berbeda). Pasang ulang IDCam atau unduh berkas resmi scrcpy v" + ScrcpyConstants.Version + ".");
        return path;
    }
}
