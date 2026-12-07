using System.Text.RegularExpressions;
using IDCam.App.Localization;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>Loc menyimpan bahasa aktif secara statis, jadi semua tes yang mengubahnya berada di satu koleksi (tidak paralel) dan mengembalikan Indonesia.</summary>
[Collection("Loc")]
public sealed class LocalizationTests : IDisposable
{
    public LocalizationTests() => Loc.SetLanguage(AppLanguage.Indonesian);

    public void Dispose() => Loc.SetLanguage(AppLanguage.Indonesian);

    [Fact]
    public void Indonesian_and_english_tables_have_the_same_keys()
        => Assert.Equal(StringsId.Table.Keys.OrderBy(k => k, StringComparer.Ordinal), StringsEn.Table.Keys.OrderBy(k => k, StringComparer.Ordinal));

    [Fact]
    public void No_text_is_empty()
    {
        Assert.DoesNotContain(StringsId.Table, p => string.IsNullOrWhiteSpace(p.Value));
        Assert.DoesNotContain(StringsEn.Table, p => string.IsNullOrWhiteSpace(p.Value));
    }

    [Fact]
    public void Format_placeholders_match_between_languages()
    {
        static string Placeholders(string text) => string.Join(",", Regex.Matches(text, @"\{\d+[^}]*\}").Select(m => Regex.Match(m.Value, @"\d+").Value).OrderBy(x => x));
        foreach (var (key, indonesian) in StringsId.Table)
            Assert.True(Placeholders(indonesian) == Placeholders(StringsEn.Table[key]), $"Placeholder tidak sama pada {key}");
    }

    [Fact]
    public void Every_loc_key_used_in_xaml_exists_in_both_tables()
    {
        var keys = XamlFiles.References(@"\{loc:Loc (\w+)\}").ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.Contains(key, StringsId.Table.Keys));
        Assert.All(keys, key => Assert.Contains(key, StringsEn.Table.Keys));
    }

    [Fact]
    public void Get_returns_text_for_the_active_language()
    {
        Assert.Equal("Tampilan", Loc.Get("Display_Title"));
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("Display", Loc.Get("Display_Title"));
    }

    [Fact]
    public void Unknown_key_returns_the_key_so_gaps_are_visible()
        => Assert.Equal("Tidak_Ada_Kunci", Loc.Get("Tidak_Ada_Kunci"));

    [Fact]
    public void Language_change_raises_event_only_when_the_language_actually_changes()
    {
        var count = 0;
        void Handler() => count++;
        Loc.LanguageChanged += Handler;
        try
        {
            Loc.SetLanguage(AppLanguage.Indonesian);
            Assert.Equal(0, count);
            Loc.SetLanguage(AppLanguage.English);
            Assert.Equal(1, count);
        }
        finally { Loc.LanguageChanged -= Handler; }
    }

    [Fact]
    public void Library_messages_are_returned_unchanged_in_indonesian()
        => Assert.Equal("Ponsel terhubung", Loc.Translate("Ponsel terhubung"));

    [Theory]
    [InlineData("Memeriksa adb…", "Checking adb…")]
    [InlineData("Ponsel terhubung", "Phone connected")]
    [InlineData("Terhubung", "Connected")]
    [InlineData("USB · Terhubung", "USB · Connected")]
    [InlineData("Wi-Fi · Menunggu izin", "Wi-Fi · Waiting for permission")]
    [InlineData("adb version gagal (kode 1).", "adb version failed (code 1).")]
    [InlineData("Android 13. Siap: tekan Nyalakan kamera.", "Android 13. Ready: press Turn camera on.")]
    [InlineData("Android 9 (API 28). Sumber kamera membutuhkan Android 12 (API 31) atau lebih baru.", "Android 9 (API 28). The camera source requires Android 12 (API 31) or newer.")]
    [InlineData("Kamera depan tidak dapat dibuka. Koneksi ke ponsel terputus saat memulai video.", "The front camera could not be opened. The connection to the phone was lost while starting video.")]
    [InlineData("Pesan yang tidak dikenal", "Pesan yang tidak dikenal")]
    public void Library_messages_are_translated_to_english(string indonesian, string english)
    {
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal(english, Loc.Translate(indonesian));
    }

    [Fact]
    public void Every_library_message_has_an_english_translation_that_differs_or_is_a_known_cognate()
    {
        Loc.SetLanguage(AppLanguage.English);
        var identicalAllowed = new HashSet<string> { "Offline", "USB", "Normal" };
        foreach (var (key, indonesian) in StringsId.Table.Where(p => p.Key.StartsWith("m_", StringComparison.Ordinal)))
        {
            var english = Loc.Translate(indonesian);
            Assert.True(english != indonesian || identicalAllowed.Contains(indonesian), $"Belum diterjemahkan: {key}");
        }
    }

    [Fact]
    public void Ui_messages_stored_as_base_text_follow_the_language()
    {
        var stored = Loc.Base("Conn_PairCodeInvalid");
        Assert.Equal("Kode pairing harus 6 digit angka.", Loc.Translate(stored));
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("The pairing code must be 6 digits.", Loc.Translate(stored));
    }

    [Fact]
    public void Localized_choice_changes_its_label_in_place_when_the_language_changes()
    {
        var choice = Choice<ThemeMode>.Localized("Theme_Light", ThemeMode.Light);
        var changed = new List<string?>();
        choice.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal("Terang", choice.Label);
        Loc.SetLanguage(AppLanguage.English);

        Assert.Equal("Light", choice.Label);
        Assert.Contains("Label", changed);
        Assert.Equal(ThemeMode.Light, choice.Value);
    }

    [Fact]
    public void Plain_choice_keeps_its_label()
    {
        var choice = new Choice<int>("30 FPS", 30);
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("30 FPS", choice.Label);
    }

    [Fact]
    public void Formatted_text_uses_the_arguments()
    {
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("Version 0.1.0", Loc.Get("About_Version", "0.1.0"));
    }

    [Fact]
    public void Component_status_text_follows_the_language()
    {
        var status = new ComponentStatus("About_Adb");
        status.Set(ComponentState.Installed, "1.0.41");
        Assert.Equal("Terpasang (Versi 1.0.41)", status.Text);
        Loc.SetLanguage(AppLanguage.English);
        Assert.Equal("Installed (version 1.0.41)", status.Text);
        status.Set(ComponentState.Missing);
        Assert.Equal("Not found", status.Text);
        Assert.False(status.IsOk);
    }
}
