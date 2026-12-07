using System.Text.Json;
using System.Text.Json.Serialization;
using IDCam.Core.Settings;
using Microsoft.Extensions.Logging;

namespace IDCam.Infrastructure.Settings;

public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // Batas ukuran file agar JSON berbahaya/rusak tidak memakan memori.
    private const long MaxFileBytes = 64 * 1024;

    private readonly string _path;
    private readonly string _installerLanguagePath;
    private readonly ILogger<JsonSettingsService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonSettingsService(AppPaths paths, ILogger<JsonSettingsService> logger)
    {
        _path = paths.SettingsFile;
        _installerLanguagePath = paths.InstallerLanguageFile;
        _logger = logger;
    }

    public AppSettings Current { get; private set; } = new();

    public event EventHandler<AppSettings>? Changed;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Current = await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<AppSettings> SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var validated = SettingsValidator.Validate(settings);
        foreach (var issue in validated.Issues)
            _logger.LogWarning("Validasi pengaturan: {Issue}", issue);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteAtomicAsync(validated.Settings, cancellationToken).ConfigureAwait(false);
            Current = validated.Settings;
        }
        finally { _gate.Release(); }

        Changed?.Invoke(this, Current);
        return Current;
    }

    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        AppSettings saved;
        try
        {
            // change membaca Current di dalam kunci: tidak ada penyimpanan lain yang bisa menyela antara baca dan tulis.
            var validated = SettingsValidator.Validate(change(Current));
            foreach (var issue in validated.Issues)
                _logger.LogWarning("Validasi pengaturan: {Issue}", issue);
            await WriteAtomicAsync(validated.Settings, cancellationToken).ConfigureAwait(false);
            Current = validated.Settings;
            saved = Current;
        }
        finally { _gate.Release(); }

        Changed?.Invoke(this, saved);
        return saved;
    }

    public Task<AppSettings> ResetAsync(CancellationToken cancellationToken = default)
        => SaveAsync(new AppSettings(), cancellationToken);

    private async Task<AppSettings> ReadAsync(CancellationToken ct)
    {
        AppSettings settings;
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                _logger.LogInformation("File pengaturan belum ada; memakai default.");
                settings = new AppSettings();
            }
            else if (info.Length > MaxFileBytes)
            {
                _logger.LogWarning("File pengaturan terlalu besar ({Bytes} byte); memakai default.", info.Length);
                settings = new AppSettings();
            }
            else
            {
                await using var stream = File.OpenRead(_path);
                var parsed = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, ct).ConfigureAwait(false);
                var validated = SettingsValidator.Validate(parsed);
                foreach (var issue in validated.Issues)
                    _logger.LogWarning("Validasi pengaturan: {Issue}", issue);
                settings = validated.Settings;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Gagal membaca pengaturan; memakai default.");
            settings = new AppSettings();
        }

        // Bahasa wizard Inno Setup harus mengalahkan default Indonesia (termasuk file pengaturan lama)
        // tepat satu kali. Setelah tersimpan, pilihan bahasa aplikasi selanjutnya dikelola oleh Settings.
        try
        {
            if (File.Exists(_installerLanguagePath))
            {
                var selected = (await File.ReadAllTextAsync(_installerLanguagePath, ct).ConfigureAwait(false)).Trim();
                AppLanguage? language = selected.Equals("english", StringComparison.OrdinalIgnoreCase)
                    ? AppLanguage.English
                    : selected.Equals("indonesian", StringComparison.OrdinalIgnoreCase)
                        ? AppLanguage.Indonesian
                        : null;

                if (language.HasValue)
                {
                    settings = SettingsValidator.Validate(settings with { Language = language.Value }).Settings;
                    await WriteAtomicAsync(settings, ct).ConfigureAwait(false);
                    File.Delete(_installerLanguagePath);
                    _logger.LogInformation("Bahasa aplikasi dari installer diterapkan: {Language}.", language.Value);
                }
                else
                {
                    _logger.LogWarning("Marker bahasa installer tidak dikenal; diabaikan.");
                    File.Delete(_installerLanguagePath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tetap gunakan bahasa pilihan installer pada sesi ini; marker dibiarkan agar dapat dicoba lagi.
            _logger.LogWarning(ex, "Tidak dapat mengonsumsi marker bahasa installer.");
        }

        return settings;
    }

    private async Task WriteAtomicAsync(AppSettings settings, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct).ConfigureAwait(false);
            }
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
