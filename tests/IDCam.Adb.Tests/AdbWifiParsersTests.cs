using IDCam.Adb;
using Xunit;

namespace IDCam.Adb.Tests;

public class AdbWifiParsersTests
{
    [Fact]
    public void Mdns_returns_only_connect_services_with_valid_endpoints()
    {
        const string output =
            "List of discovered mdns services\n" +
            "adb-ABC123\t_adb-tls-connect._tcp.\t192.168.1.20:41235\n" +
            "adb-ABC123\t_adb-tls-pairing._tcp.\t192.168.1.20:37123\n" +
            "adb-ABC123\t_adb-tls-connect._tcp.\t192.168.1.20:41235\n" +    // duplikat
            "adb-OTHER\t_adb-tls-connect._tcp.\t192.168.1.77:40001\n" +
            "adb-BAD\t_adb-tls-connect._tcp.\tnot-an-endpoint\n";
        var endpoints = AdbWifiParsers.ParseMdnsConnectEndpoints(output);
        Assert.Equal(new[] { "192.168.1.20:41235", "192.168.1.77:40001" }, endpoints.Select(e => e.ToString()).ToArray());
    }

    [Fact]
    public void Mdns_with_empty_or_unknown_output_is_empty()
    {
        Assert.Empty(AdbWifiParsers.ParseMdnsConnectEndpoints(null));
        Assert.Empty(AdbWifiParsers.ParseMdnsConnectEndpoints("List of discovered mdns services\n"));
        Assert.Empty(AdbWifiParsers.ParseMdnsConnectEndpoints("error: mdns tidak didukung\n"));
    }
}
