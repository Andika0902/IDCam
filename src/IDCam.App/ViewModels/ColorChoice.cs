using System.Windows.Media;

namespace IDCam.App.ViewModels;

/// <summary>Satu warna siap pakai di pemilih Warna Hamparan.</summary>
public sealed record ColorChoice(string Hex)
{
    public Brush Brush => OverlayColors.ToBrush(Hex);
}

public static class OverlayColors
{
    public static readonly IReadOnlyList<string> Presets = new[]
    {
        "#5CE1E6", "#FFFFFF", "#FFD60A", "#34C759", "#FF9F0A", "#FF453A", "#FF6BD6", "#0A84FF", "#BF5AF2"
    };

    /// <summary>Menerima "#RRGGBB" atau "RRGGBB" (huruf besar/kecil). Mengembalikan bentuk baku "#RRGGBB".</summary>
    public static bool TryNormalize(string? text, out string hex)
    {
        hex = string.Empty;
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value)) return false;
        if (value[0] != '#') value = "#" + value;
        if (value.Length != 7 || !value.Skip(1).All(Uri.IsHexDigit)) return false;
        hex = value.ToUpperInvariant();
        return true;
    }

    public static SolidColorBrush ToBrush(string hex, double opacity = 1.0)
    {
        var color = TryNormalize(hex, out var normalized)
            ? (Color)ColorConverter.ConvertFromString(normalized)
            : Colors.White;
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }
}
