using System.Globalization;
using System.Text.RegularExpressions;
using IDCam.Core.Settings;

namespace IDCam.App.Localization;

/// <summary>
/// Sumber teks antarmuka. Teks milik App diambil lewat kunci (<see cref="Get(string)"/>). Pesan berbahasa Indonesia yang datang dari library
/// (IDCam.Adb dan IDCam.Streaming, yang tidak diubah) diterjemahkan di batas App lewat <see cref="Translate"/>; pesan yang tidak dikenal
/// ditampilkan apa adanya (Indonesia) agar tidak ada informasi yang hilang.
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, string> LibraryEnglish = BuildLibraryMap();

    private static readonly (Regex Pattern, Func<Match, string> English)[] Patterns =
    {
        (new Regex(@"^(?<what>.+) gagal \(kode (?<code>-?\d+)\)\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"{m.Groups["what"].Value} failed (code {m.Groups["code"].Value})."),
        (new Regex(@"^Kamera (?<label>depan|belakang) tidak dapat dibuka\. (?<inner>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline),
            m => $"The {(m.Groups["label"].Value == "depan" ? "front" : "back")} camera could not be opened. {Translate(m.Groups["inner"].Value)}"),
        (new Regex(@"^Android (?<rel>.+) \(API (?<api>\d+)\)\. Sumber kamera membutuhkan Android 12 \(API 31\) atau lebih baru\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"Android {m.Groups["rel"].Value} (API {m.Groups["api"].Value}). The camera source requires Android 12 (API 31) or newer."),
        (new Regex(@"^Android (?<rel>.+)\. Siap: tekan Nyalakan kamera\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"Android {m.Groups["rel"].Value}. Ready: press Turn camera on."),
        (new Regex(@"^Berkas server kamera tidak ditemukan\. Letakkan (?<file>.+) di folder tools\\scrcpy di samping IDCam\.exe\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"The camera server file was not found. Place {m.Groups["file"].Value} in the tools\\scrcpy folder next to IDCam.exe."),
        (new Regex(@"^Berkas server kamera tidak cocok dengan versi yang diharapkan \(checksum berbeda\)\. Pasang ulang IDCam atau unduh berkas resmi scrcpy v(?<ver>.+)\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"The camera server file does not match the expected version (different checksum). Reinstall IDCam or download the official scrcpy v{m.Groups["ver"].Value} file."),
        // Subjudul perangkat: "{USB|Wi-Fi} · {kata status}"
        (new Regex(@"^(?<a>.+) · (?<b>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            m => $"{Translate(m.Groups["a"].Value)} · {Translate(m.Groups["b"].Value)}"),
    };

    public static AppLanguage Language { get; private set; } = AppLanguage.Indonesian;

    /// <summary>Dipicu di UI thread setelah bahasa berganti.</summary>
    public static event Action? LanguageChanged;

    public static CultureInfo Culture => Language == AppLanguage.English ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("id-ID");

    public static void SetLanguage(AppLanguage language)
    {
        if (language == Language) return;
        Language = language;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key) => Get(Language, key);

    public static string Get(string key, params object[] args) => string.Format(Culture, Get(key), args);

    /// <summary>Teks bahasa dasar (Indonesia) untuk sebuah kunci. ViewModel menyimpan teks dasar lalu menerjemahkannya saat ditampilkan, sehingga pesan ikut berganti bahasa.</summary>
    public static string Base(string key) => Get(AppLanguage.Indonesian, key);

    public static string Get(AppLanguage language, string key)
    {
        var table = language == AppLanguage.English ? StringsEn.Table : StringsId.Table;
        if (table.TryGetValue(key, out var text)) return text;
        // Cadangan: bahasa dasar (Indonesia), lalu kuncinya sendiri agar kekurangan terlihat jelas.
        return StringsId.Table.TryGetValue(key, out var fallback) ? fallback : key;
    }

    /// <summary>Menerjemahkan pesan berbahasa Indonesia dari library. Pada bahasa Indonesia, atau bila pesan tidak dikenal, mengembalikan pesan apa adanya.</summary>
    public static string Translate(string? message)
    {
        if (string.IsNullOrEmpty(message)) return message ?? string.Empty;
        if (Language == AppLanguage.Indonesian) return message;
        if (LibraryEnglish.TryGetValue(message, out var english)) return english;
        foreach (var (pattern, convert) in Patterns)
        {
            var match = pattern.Match(message);
            if (match.Success) return convert(match);
        }
        return message;
    }

    private static Dictionary<string, string> BuildLibraryMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, indonesian) in StringsId.Table)
        {
            if (StringsEn.Table.TryGetValue(key, out var english)) map[indonesian] = english;
        }
        return map;
    }
}
