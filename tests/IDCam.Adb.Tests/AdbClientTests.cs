using IDCam.Adb;
using IDCam.Adb.Process;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

public class AdbClientTests
{
    private static (AdbClient Client, FakeProcessRunner Runner, FixedLocator Locator) Create()
    {
        var runner = new FakeProcessRunner();
        var locator = new FixedLocator();
        return (new AdbClient(runner, locator, NullLogger<AdbClient>.Instance), runner, locator);
    }

    [Fact]
    public async Task ListDevices_parses_output_and_uses_expected_args()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, "List of devices attached\nAAA device model:Pixel_7\n", "", false);
        var devices = await client.ListDevicesAsync();
        Assert.Equal("AAA", Assert.Single(devices).Serial);
        Assert.Equal(new[] { "devices", "-l" }, runner.Calls[0].Args);
    }

    [Fact]
    public async Task Missing_adb_throws_NotFound()
    {
        var (client, _, locator) = Create();
        locator.Path = null;
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.ListDevicesAsync());
        Assert.Equal(AdbErrorKind.NotFound, ex.Kind);
    }

    [Fact]
    public async Task Timeout_throws_Timeout()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(-1, "", "", true);
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.ListDevicesAsync());
        Assert.Equal(AdbErrorKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task Nonzero_exit_throws_CommandFailed()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(1, "", "boom", false);
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.ListDevicesAsync());
        Assert.Equal(AdbErrorKind.CommandFailed, ex.Kind);
    }

    [Fact]
    public async Task GetProps_parses_four_lines_and_passes_serial_safely()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, "Google\nPixel 7\n14\n34\n", "", false);
        var props = await client.GetPropsAsync("ABC123");
        Assert.Equal(new DeviceProps("Google", "Pixel 7", "14", 34), props);
        Assert.Equal("-s", runner.Calls[0].Args[0]);
        Assert.Equal("ABC123", runner.Calls[0].Args[1]);
    }

    [Fact]
    public async Task GetProps_rejects_bad_serial_without_running_adb()
    {
        var (client, runner, _) = Create();
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.GetPropsAsync("-s evil"));
        Assert.Equal(AdbErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task GetProps_with_garbage_output_fails()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, "Google\nPixel\n14\nbukan-angka\n", "", false);
        await Assert.ThrowsAsync<AdbException>(() => client.GetPropsAsync("ABC"));
    }

    [Fact]
    public async Task Pair_sends_code_through_stdin_not_arguments()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, "Successfully paired to 192.168.1.20:37123 [guid=adb-X]\n", "", false);
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:37123", out var ep));
        await client.PairAsync(ep, "123456");
        var call = runner.Calls[0];
        Assert.Equal(new[] { "pair", "192.168.1.20:37123" }, call.Args);
        Assert.Equal("123456", call.Stdin);
        Assert.False(call.Args.Contains("123456"));
    }

    [Fact]
    public async Task Pair_failure_message_does_not_echo_adb_output()
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, "Failed: Wrong password or connection was dropped\n", "", false);
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:37123", out var ep));
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.PairAsync(ep, "123456"));
        Assert.Equal(AdbErrorKind.CommandFailed, ex.Kind);
        Assert.DoesNotContain("123456", ex.Message);
    }

    [Fact]
    public async Task Pair_rejects_invalid_code_without_running_adb()
    {
        var (client, runner, _) = Create();
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:37123", out var ep));
        var ex = await Assert.ThrowsAsync<AdbException>(() => client.PairAsync(ep, "12"));
        Assert.Equal(AdbErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("connected to 192.168.1.20:5555", true)]
    [InlineData("already connected to 192.168.1.20:5555", true)]
    [InlineData("failed to connect to '192.168.1.20:5555': Connection refused", false)]
    [InlineData("cannot connect to 192.168.1.20:5555: No route to host", false)]
    [InlineData("failed to authenticate to 192.168.1.20:5555", false)]
    public async Task Connect_is_judged_by_output_because_exit_code_is_always_zero(string output, bool success)
    {
        var (client, runner, _) = Create();
        runner.Handler = _ => new ProcessResult(0, output + "\n", "", false);
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:5555", out var ep));
        if (success) await client.ConnectAsync(ep);
        else await Assert.ThrowsAsync<AdbException>(() => client.ConnectAsync(ep));
    }

    [Fact]
    public async Task Disconnect_uses_endpoint_argument()
    {
        var (client, runner, _) = Create();
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:5555", out var ep));
        await client.DisconnectAsync(ep);
        Assert.Equal(new[] { "disconnect", "192.168.1.20:5555" }, runner.Calls[0].Args);
    }
}
