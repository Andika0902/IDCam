using System.Globalization;
using System.Text.RegularExpressions;
using IDCam.Streaming.H264;

namespace IDCam.Streaming.Device;

public static class AndroidDisplaySize
{
    private static readonly Regex SizeLine = new(@"^\s*(?<kind>Physical|Override) size:\s*(?<w>\d+)x(?<h>\d+)\s*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static VideoDimensions? Parse(string text)
    {
        VideoDimensions? physical = null, overridden = null;
        foreach (Match match in SizeLine.Matches(text))
        {
            if (!int.TryParse(match.Groups["w"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                || !int.TryParse(match.Groups["h"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var h)
                || w < 2 || h < 2 || w > 10000 || h > 10000) continue;
            var size = new VideoDimensions(Math.Max(w, h), Math.Min(w, h));
            if ((double)size.Width / size.Height > 4) continue;
            if (match.Groups["kind"].Value == "Override") overridden = size;
            else physical = size;
        }
        return overridden ?? physical;
    }

    public static string Ratio(VideoDimensions size)
    {
        var a = size.Width;
        var b = size.Height;
        if (a < 1 || b < 1) throw new ArgumentOutOfRangeException(nameof(size));
        while (b != 0) (a, b) = (b, a % b);
        return string.Create(CultureInfo.InvariantCulture, $"{size.Width / a}:{size.Height / a}");
    }
}
