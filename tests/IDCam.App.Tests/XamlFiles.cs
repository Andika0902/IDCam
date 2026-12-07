using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.IO;

namespace IDCam.App.Tests;

internal static class XamlFiles
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static string Root => Path.Combine(AppContext.BaseDirectory, "app-xaml");

    /// <summary>Semua XAML App, kecuali halaman lama SettingsView yang tidak dipakai di mana pun.</summary>
    public static IEnumerable<string> All() =>
        Directory.EnumerateFiles(Root, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals("SettingsView.xaml", StringComparison.OrdinalIgnoreCase));

    public static ISet<string> PaletteKeys(string fileName)
    {
        var doc = XDocument.Load(Path.Combine(Root, "Themes", fileName));
        return doc.Descendants().Select(e => (string?)e.Attribute(X + "Key")).Where(k => k is not null).Select(k => k!).ToHashSet(StringComparer.Ordinal);
    }

    public static string PaletteColor(string fileName, string brushKey)
    {
        var doc = XDocument.Load(Path.Combine(Root, "Themes", fileName));
        var element = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == brushKey);
        return (string)element.Attribute("Color")!;
    }

    public static IEnumerable<string> References(string pattern)
        => All().SelectMany(f => Regex.Matches(File.ReadAllText(f), pattern).Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal);
}
