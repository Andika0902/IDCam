using System.Net;

namespace IDCam.Adb;

public sealed record IpAddressParseResult(IPAddress? Address, string? Error)
{
    public bool IsValid => Address is not null;
}

/// <summary>
/// ADB TCP/IP. Port bersifat konfigurasi INTERNAL: tidak pernah diminta dari pengguna dan tidak pernah ditampilkan di UI.
/// </summary>
public static class AdbTcpIp
{
    public const int DefaultPort = 5555;

    public static AdbEndpoint EndpointFor(IPAddress address) => new(address, DefaultPort);

    /// <summary>
    /// Memvalidasi isian "Alamat IP HP": hanya IPv4 bertitik empat bagian, tanpa port, bukan alamat khusus
    /// (loopback = emulator, 0.0.0.0, broadcast, multicast, link-local).
    /// </summary>
    public static IpAddressParseResult ParseIpAddress(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new IpAddressParseResult(null, "Isi alamat IP HP, misalnya 192.168.1.20.");

        text = text.Trim();
        if (text.Contains(':'))
            return new IpAddressParseResult(null, "Isi hanya alamat IP HP (IPv4) tanpa port, misalnya 192.168.1.20.");

        var parts = text.Split('.');
        if (parts.Length != 4)
            return new IpAddressParseResult(null, "Alamat IP tidak valid. Contoh yang benar: 192.168.1.20.");

        var bytes = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            var p = parts[i];
            if (p.Length is < 1 or > 3 || !p.All(char.IsAsciiDigit) || int.Parse(p) > 255)
                return new IpAddressParseResult(null, "Alamat IP tidak valid. Contoh yang benar: 192.168.1.20.");
            bytes[i] = (byte)int.Parse(p);
        }

        var invalidForPhone =
            bytes[0] == 0 || bytes[0] == 127 ||                       // tidak valid / loopback (emulator)
            bytes[0] >= 224 ||                                        // multicast, cadangan, broadcast
            (bytes[0] == 169 && bytes[1] == 254);                     // link-local
        if (invalidForPhone)
            return new IpAddressParseResult(null, "Alamat IP ini tidak dapat dipakai untuk HP di jaringan Wi-Fi. Periksa kembali alamatnya.");

        return new IpAddressParseResult(new IPAddress(bytes), null);
    }
}
