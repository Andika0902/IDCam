namespace IDCam.Adb;

/// <summary>Pengurai keluaran perintah adb untuk koneksi Wi-Fi. Semua toleran: keluaran tak dikenal menghasilkan null/kosong, bukan exception.</summary>
public static class AdbWifiParsers
{
    /// <summary>Dari <c>adb mdns services</c>: baris layanan "_adb-tls-connect._tcp" dengan alamat ip:port di kolom terakhir.</summary>
    public static IReadOnlyList<AdbEndpoint> ParseMdnsConnectEndpoints(string? output)
    {
        var result = new List<AdbEndpoint>();
        if (string.IsNullOrWhiteSpace(output)) return result;

        foreach (var raw in output.Split('\n'))
        {
            var tokens = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) continue;
            if (!tokens.Any(t => t.Contains("_adb-tls-connect", StringComparison.Ordinal))) continue;
            if (AdbEndpoint.TryParse(tokens[^1], out var endpoint) && !result.Contains(endpoint))
                result.Add(endpoint);
        }
        return result;
    }
}
