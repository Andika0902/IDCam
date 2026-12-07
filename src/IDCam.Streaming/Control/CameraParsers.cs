using System.Globalization;
using System.Text.RegularExpressions;

namespace IDCam.Streaming.Control;

/// <summary>Membaca baris log server scrcpy yang mengonfirmasi perintah kamera (CameraCapture.java: Ln.i "Set camera zoom: x", "Turn camera torch on/off", Ln.e "Camera error").</summary>
public static class ServerLogParser
{
    public static bool TryParseZoom(string line, out double zoom)
    {
        zoom = 0;
        const string marker = "Set camera zoom:";
        var i = line.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return false;
        var text = line[(i + marker.Length)..].Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out zoom) && zoom > 0 && double.IsFinite(zoom);
    }

    public static bool TryParseTorch(string line, out bool on)
    {
        on = false;
        if (line.Contains("Turn camera torch on", StringComparison.Ordinal)) { on = true; return true; }
        return line.Contains("Turn camera torch off", StringComparison.Ordinal);
    }

    public static bool IsCameraError(string line) => line.Contains("Camera error", StringComparison.Ordinal);
}

/// <summary>Membaca keluaran <c>list_cameras=true</c>: <c>--camera-id=0    (back, 4000x3000, fps={15, 30}, zoom-range=[0.6, 10])</c>.</summary>
public static class CameraListParser
{
    private static readonly Regex Entry = new(@"--camera-id=(?<id>\S+)\s+\((?<facing>[a-z]+),", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Zoom = new(@"zoom-range=\[(?<range>[^\]]+)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<CameraInfo> Parse(string output)
    {
        var list = new List<CameraInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var m = Entry.Match(raw);
            if (!m.Success) continue;
            list.Add(new CameraInfo(m.Groups["id"].Value, m.Groups["facing"].Value, ParseZoomMax(raw)));
        }
        return list;
    }

    private static double? ParseZoomMax(string line)
    {
        var m = Zoom.Match(line);
        if (!m.Success) return null;
        // Pemisah antar-angka adalah ", " (koma + spasi). Koma tanpa spasi adalah pecahan desimal pada locale ponsel tertentu ("0,6").
        var parts = m.Groups["range"].Value.Split(", ", StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return null;
        var text = parts[1].Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var max) && max > 0 && double.IsFinite(max) ? max : null;
    }
}

/// <summary>
/// Membaca info flash per kamera dari <c>dumpsys media.camera</c>. Bagian per kamera diawali "Camera HAL device ...": id adalah segmen terakhir
/// nama perangkat. Bentuk yang dikenali: "Has a flash unit: true|false" atau "android.flash.info.available" diikuti [TRUE]/[FALSE].
/// Format dumpsys berbeda antar versi Android dan belum diverifikasi pada Xiaomi 12T; bila tidak ada yang cocok hasilnya kosong dan pemanggil memakai cadangan.
/// </summary>
public static class CameraFlashParser
{
    private static readonly Regex Header = new(@"Camera HAL device\s+(?<name>\S+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Unit = new(@"Has a flash unit:\s*(?<v>true|false)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static IReadOnlyDictionary<string, bool> Parse(string dump)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        string? id = null;
        var lines = dump.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var h = Header.Match(line);
            if (h.Success)
            {
                var name = h.Groups["name"].Value.TrimEnd(':');
                var slash = name.LastIndexOf('/');
                var tail = slash >= 0 ? name[(slash + 1)..] : name;
                id = tail.Length > 0 && tail.All(char.IsAsciiDigit) ? tail : null;
                continue;
            }
            if (id is null || result.ContainsKey(id)) continue;

            var u = Unit.Match(line);
            if (u.Success) { result[id] = u.Groups["v"].Value.Equals("true", StringComparison.OrdinalIgnoreCase); continue; }

            if (line.Contains("android.flash.info.available", StringComparison.Ordinal))
            {
                for (var j = i + 1; j <= i + 2 && j < lines.Length; j++)
                {
                    if (lines[j].Contains("TRUE", StringComparison.OrdinalIgnoreCase)) { result[id] = true; break; }
                    if (lines[j].Contains("FALSE", StringComparison.OrdinalIgnoreCase)) { result[id] = false; break; }
                }
            }
        }
        return result;
    }

    /// <summary>Cadangan tingkat perangkat: ada fitur android.hardware.camera.flash di <c>pm list features</c>.</summary>
    public static bool HasFlashFeature(string features)
        => features.Split('\n').Any(l => l.Trim().Equals("feature:android.hardware.camera.flash", StringComparison.Ordinal));
}
