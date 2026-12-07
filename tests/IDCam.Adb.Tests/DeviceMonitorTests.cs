using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

public class DeviceMonitorTests
{
    private sealed class FakeClient : IAdbClient
    {
        public Func<IReadOnlyList<AdbDevice>> Devices { get; set; } = () => Array.Empty<AdbDevice>();
        public Func<string, DeviceProps> Props { get; set; } = _ => new DeviceProps("Google", "Pixel", "14", 34);
        public int ListCalls { get; private set; }
        public int PropsCalls { get; private set; }

        public Task<string> GetVersionAsync(CancellationToken ct = default) => Task.FromResult("adb");
        public Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken ct = default) { ListCalls++; return Task.FromResult(Devices()); }
        public Task<DeviceProps> GetPropsAsync(string serial, CancellationToken ct = default) { PropsCalls++; return Task.FromResult(Props(serial)); }
        public Task PairAsync(AdbEndpoint e, string c, CancellationToken ct = default) => Task.CompletedTask;
        public Task ConnectAsync(AdbEndpoint e, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(AdbEndpoint e, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<AdbEndpoint>> DiscoverConnectEndpointsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AdbEndpoint>>(Array.Empty<AdbEndpoint>());
    }

    private static DeviceMonitor Create(FakeClient client)
        => new(client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));

    [Fact]
    public async Task No_devices_gives_Ready_status_with_empty_list()
    {
        var monitor = Create(new FakeClient());
        Assert.Equal(AdbStatus.Ready, await monitor.RefreshAsync());
        Assert.Equal(AdbStatus.Ready, monitor.Current.Status);
        Assert.Empty(monitor.Current.Devices);
    }

    [Fact]
    public async Task Connected_device_becomes_Ready_when_api_is_enough()
    {
        var client = new FakeClient { Devices = () => new[] { new AdbDevice("AAA", DeviceState.Device, "Pixel 7") } };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        var item = Assert.Single(monitor.Current.Devices);
        Assert.Equal(StreamReadiness.Ready, item.Readiness);
        Assert.Equal(34, item.Props!.ApiLevel);
    }

    [Fact]
    public async Task Old_android_is_flagged()
    {
        var client = new FakeClient
        {
            Devices = () => new[] { new AdbDevice("AAA", DeviceState.Device) },
            Props = _ => new DeviceProps("X", "Old", "10", 29)
        };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.UnsupportedAndroid, monitor.Current.Devices[0].Readiness);
    }

    [Fact]
    public async Task Unauthorized_device_does_not_query_props()
    {
        var client = new FakeClient { Devices = () => new[] { new AdbDevice("AAA", DeviceState.Unauthorized) } };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.NotAuthorized, monitor.Current.Devices[0].Readiness);
        Assert.Equal(0, client.PropsCalls);
    }

    [Fact]
    public async Task Props_are_cached_between_polls()
    {
        var client = new FakeClient { Devices = () => new[] { new AdbDevice("AAA", DeviceState.Device) } };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        Assert.Equal(1, client.PropsCalls);
    }

    [Fact]
    public async Task Cache_is_dropped_when_device_disappears()
    {
        var present = true;
        var client = new FakeClient { Devices = () => present ? new[] { new AdbDevice("AAA", DeviceState.Device) } : Array.Empty<AdbDevice>() };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        present = false;
        await monitor.RefreshAsync();
        present = true;
        await monitor.RefreshAsync();
        Assert.Equal(2, client.PropsCalls);
    }

    [Fact]
    public async Task Props_failure_shows_Checking_then_Unavailable_after_three_attempts()
    {
        var client = new FakeClient
        {
            Devices = () => new[] { new AdbDevice("AAA", DeviceState.Device) },
            Props = _ => throw new AdbException(AdbErrorKind.CommandFailed, "gagal")
        };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.Checking, monitor.Current.Devices[0].Readiness);
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.Unavailable, monitor.Current.Devices[0].Readiness);
        Assert.Equal(3, client.PropsCalls);
    }

    [Fact]
    public async Task Missing_adb_reports_NotFound()
    {
        var client = new FakeClient { Devices = () => throw new AdbException(AdbErrorKind.NotFound, "x") };
        var monitor = Create(client);
        Assert.Equal(AdbStatus.NotFound, await monitor.RefreshAsync());
        Assert.Empty(monitor.Current.Devices);
    }

    [Fact]
    public async Task Adb_failure_reports_Failed()
    {
        var client = new FakeClient { Devices = () => throw new AdbException(AdbErrorKind.Timeout, "x") };
        var monitor = Create(client);
        Assert.Equal(AdbStatus.Failed, await monitor.RefreshAsync());
    }

    [Fact]
    public async Task Changed_fires_only_on_actual_change()
    {
        var client = new FakeClient { Devices = () => new[] { new AdbDevice("AAA", DeviceState.Device) } };
        var monitor = Create(client);
        var count = 0;
        monitor.Changed += (_, _) => count++;
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Throwing_handler_does_not_break_monitor()
    {
        var monitor = Create(new FakeClient { Devices = () => new[] { new AdbDevice("AAA", DeviceState.Offline) } });
        monitor.Changed += (_, _) => throw new InvalidOperationException("handler");
        Assert.Equal(AdbStatus.Ready, await monitor.RefreshAsync());
    }

    [Fact]
    public async Task Loop_polls_repeatedly_and_stops_cleanly()
    {
        var client = new FakeClient();
        var monitor = Create(client);
        monitor.Start();
        monitor.Start(); // idempotent
        await Task.Delay(300);
        await monitor.StopAsync();
        var callsAtStop = client.ListCalls;
        Assert.True(callsAtStop >= 3);
        await Task.Delay(100);
        Assert.Equal(callsAtStop, client.ListCalls);
    }

    [Fact]
    public async Task Device_state_change_is_published()
    {
        var state = DeviceState.Unauthorized;
        var client = new FakeClient { Devices = () => new[] { new AdbDevice("AAA", state) } };
        var monitor = Create(client);
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.NotAuthorized, monitor.Current.Devices[0].Readiness);
        state = DeviceState.Device;
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.Ready, monitor.Current.Devices[0].Readiness);
    }
}
