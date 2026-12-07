using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace IDCam.Adb;

/// <summary>Alamat ip:port yang sudah tervalidasi untuk adb connect/pair/disconnect.</summary>
public readonly record struct AdbEndpoint(IPAddress Address, int Port)
{
    public override string ToString()
        => Address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{Address}]:{Port}" : $"{Address}:{Port}";

    /// <summary>Alamat ip:port (mis. endpoint pairing atau koneksi Wireless Debugging, serial ip:port). Port WAJIB: tidak ada port bawaan.</summary>
    public static bool TryParse(string? text, out AdbEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.Length > 64) return false;

        string hostPart;
        string? portPart = null;

        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) return false;
            hostPart = text[1..close];
            var tail = text[(close + 1)..];
            if (tail.Length > 0)
            {
                if (!tail.StartsWith(':')) return false;
                portPart = tail[1..];
            }
        }
        else
        {
            var colon = text.LastIndexOf(':');
            if (colon >= 0 && text.IndexOf(':') == colon)   // tepat satu titik dua: IPv4:port
            {
                hostPart = text[..colon];
                portPart = text[(colon + 1)..];
            }
            else if (colon < 0) hostPart = text;
            else return false;                               // IPv6 tanpa kurung ambigu
        }

        // Hanya alamat IP literal; nama host tidak diterima.
        if (!IPAddress.TryParse(hostPart, out var address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetwork && hostPart.Split('.').Length != 4) return false;

        if (portPart is null) return false;   // Wireless Debugging memakai port acak; port wajib diisi
        if (!int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            return false;

        endpoint = new AdbEndpoint(address, port);
        return true;
    }
}

public static partial class AdbInput
{
    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex PairingCodePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:\-\[\]]{0,127}$")]
    private static partial Regex SerialPattern();

    public static bool IsValidPairingCode(string? code) => code is not null && PairingCodePattern().IsMatch(code);

    /// <summary>Serial tidak boleh diawali '-' (dikira opsi) atau memuat karakter aneh.</summary>
    public static bool IsValidSerial(string? serial) => serial is not null && SerialPattern().IsMatch(serial);
}
