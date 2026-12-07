using IDCam.Adb;
using IDCam.Adb.Process;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

public class AdbClientWifiTests
{
    private static (AdbClient Client, FakeProcessRunner Runner) Create()
    {
        var runner = new FakeProcessRunner();
        return (new AdbClient(runner, new FixedLocator(), NullLogger<AdbClient>.Instance), runner);
    }

    [Fact]
    public async Task Mdns_discovery_returns_connect_endpoints()
    {
        var (client, runner) = Create();
        runner.Handler = _ => new ProcessResult(0,
            "List of discovered mdns services\nadb-ABC\t_adb-tls-connect._tcp.\t192.168.1.20:41235\nadb-ABC\t_adb-tls-pairing._tcp.\t192.168.1.20:37123\n", "", false);
        var endpoints = await client.DiscoverConnectEndpointsAsync();
        Assert.Equal("192.168.1.20:41235", Assert.Single(endpoints).ToString());
        Assert.Equal(new[] { "mdns", "services" }, runner.Calls[0].Args);
    }

    [Fact]
    public async Task Props_include_hardware_serial_when_present()
    {
        var (client, runner) = Create();
        runner.Handler = _ => new ProcessResult(0, "Xiaomi\n22071212AG\n15\n35\nJ7Z5T8MVS4PNFIRS\n", "", false);
        var props = await client.GetPropsAsync("J7Z5T8MVS4PNFIRS");
        Assert.Equal("J7Z5T8MVS4PNFIRS", props.HardwareSerial);
        Assert.Equal(35, props.ApiLevel);
    }

    [Fact]
    public async Task Props_without_hardware_serial_still_work()
    {
        var (client, runner) = Create();
        runner.Handler = _ => new ProcessResult(0, "Xiaomi\n22071212AG\n15\n35\n", "", false);
        Assert.Null((await client.GetPropsAsync("ABC")).HardwareSerial);
    }

    [Fact]
    public async Task The_wireless_debugging_flow_never_runs_adb_tcpip_or_uses_port_5555()
    {
        var (client, runner) = Create();
        runner.Handler = args => args[0] switch
        {
            "pair" => new ProcessResult(0, "Successfully paired to 192.168.1.20:37123\n", "", false),
            "mdns" => new ProcessResult(0, "adb-X\t_adb-tls-connect._tcp.\t192.168.1.20:41235\n", "", false),
            "connect" => new ProcessResult(0, "connected to 192.168.1.20:41235\n", "", false),
            _ => new ProcessResult(0, "", "", false)
        };
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:37123", out var pairEp));
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:41235", out var connectEp));

        await client.PairAsync(pairEp, "123456");
        await client.DiscoverConnectEndpointsAsync();
        await client.ConnectAsync(connectEp);
        await client.DisconnectAsync(connectEp);

        var allArgs = runner.Calls.SelectMany(c => c.Args).ToList();
        Assert.DoesNotContain("tcpip", allArgs);
        Assert.DoesNotContain(allArgs, a => a.Contains(":5555", StringComparison.Ordinal));
        Assert.Equal(new[] { "pair", "mdns", "connect", "disconnect" }, runner.Calls.Select(c => c.Args[0]).ToArray());
    }
}
