using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

/// <summary>Identitas perangkat = serial adb. Model hanya label. Berangkat dari keluaran adb nyata di Windows pengguna.</summary>
public class DeviceIdentityTests
{
    // Keluaran asli pengguna (HP fisik + emulator offline). Emulator harus hilang total.
    private const string RealOutput =
        "List of devices attached\n" +
        "J7Z5T8MVS4PNFIRS device product model:22071212AG device transport_id:10\n" +
        "emulator-5562 offline transport_id:25\n";

    private const string PhoneOnly =
        "List of devices attached\nJ7Z5T8MVS4PNFIRS device product model:22071212AG device transport_id:10\n";

    private static DeviceMonitor Monitor(FakeAdbClient client)
        => new(client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));

    [Fact]
    public async Task Single_physical_phone_yields_exactly_one_entry_keyed_by_serial()
    {
        var client = new FakeAdbClient { Devices = () => AdbDevicesParser.Parse(PhoneOnly) };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();

        var item = Assert.Single(monitor.Current.Devices);
        Assert.Equal("J7Z5T8MVS4PNFIRS", item.Device.Serial);
        Assert.Equal(DeviceKind.Usb, item.Device.Kind);
        Assert.Equal(StreamReadiness.Ready, item.Readiness);
        Assert.Equal("22071212AG", DeviceLabels.Name(item));
    }

    [Fact]
    public async Task Repeated_polls_with_same_serial_never_create_a_second_entry()
    {
        var client = new FakeAdbClient { Devices = () => AdbDevicesParser.Parse(PhoneOnly) };
        var monitor = Monitor(client);
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        for (var i = 0; i < 25; i++)
        {
            await monitor.RefreshAsync();
            Assert.Single(monitor.Current.Devices);
        }
        Assert.Equal(1, changes);
        Assert.Equal(1, client.PropsCalls);
    }

    [Fact]
    public async Task Device_that_gains_a_model_later_is_the_same_entry_not_a_new_one()
    {
        var withModel = false;
        var client = new FakeAdbClient
        {
            Devices = () => new[] { new AdbDevice("J7Z5T8MVS4PNFIRS", DeviceState.Device, withModel ? "22071212AG" : null) },
            Props = _ => throw new AdbException(AdbErrorKind.CommandFailed, "belum siap")
        };
        var monitor = Monitor(client);

        await monitor.RefreshAsync();
        Assert.Equal("Ponsel Android", DeviceLabels.Name(Assert.Single(monitor.Current.Devices)));

        withModel = true;
        await monitor.RefreshAsync();
        var item = Assert.Single(monitor.Current.Devices);
        Assert.Equal("J7Z5T8MVS4PNFIRS", item.Device.Serial);
        Assert.Equal("22071212AG", DeviceLabels.Name(item));
        Assert.Equal("J7Z5T8MVS4PNFIRS", monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task Two_physical_phones_with_same_model_stay_two_entries()
    {
        var client = new FakeAdbClient
        {
            Devices = () => new[]
            {
                new AdbDevice("AAAA1111", DeviceState.Device, "22071212AG"),
                new AdbDevice("BBBB2222", DeviceState.Device, "22071212AG")
            }
        };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();

        Assert.Equal(2, monitor.Current.Devices.Count);
        Assert.Equal(new[] { "AAAA1111", "BBBB2222" }, monitor.Current.Devices.Select(d => d.Device.Serial).ToArray());
    }

    [Fact]
    public async Task Disconnect_then_reconnect_keeps_one_entry_each_time_and_rereads_props()
    {
        var present = true;
        var client = new FakeAdbClient { Devices = () => present ? AdbDevicesParser.Parse(PhoneOnly) : AdbDevicesParser.Parse("List of devices attached\n") };
        var monitor = Monitor(client);

        await monitor.RefreshAsync();
        Assert.Single(monitor.Current.Devices);

        present = false;
        await monitor.RefreshAsync();
        Assert.Empty(monitor.Current.Devices);
        Assert.Null(monitor.Current.ActiveSerial);

        present = true;
        await monitor.RefreshAsync();
        var item = Assert.Single(monitor.Current.Devices);
        Assert.Equal("J7Z5T8MVS4PNFIRS", item.Device.Serial);
        Assert.Equal(StreamReadiness.Ready, item.Readiness);
        Assert.Equal(2, client.PropsCalls);
    }

    [Fact]
    public async Task Phone_going_unauthorized_offline_then_ready_is_never_ready_in_between()
    {
        var state = DeviceState.Unauthorized;
        var client = new FakeAdbClient { Devices = () => new[] { new AdbDevice("J7Z5T8MVS4PNFIRS", state, "22071212AG") } };
        var monitor = Monitor(client);

        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.NotAuthorized, monitor.Current.Devices[0].Readiness);
        Assert.Null(monitor.Current.StreamTarget);
        state = DeviceState.Offline;
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.Offline, monitor.Current.Devices[0].Readiness);
        Assert.Null(monitor.Current.StreamTarget);
        state = DeviceState.Device;
        await monitor.RefreshAsync();
        Assert.Equal(StreamReadiness.Ready, monitor.Current.Devices[0].Readiness);
        Assert.NotNull(monitor.Current.StreamTarget);
        Assert.Single(monitor.Current.Devices);
    }

    [Fact]
    public void Parser_collapses_duplicate_serials_and_prefers_the_active_one()
    {
        var output = "List of devices attached\nAAA offline transport_id:1\nBBB device\nAAA device model:Pixel_7 transport_id:2\n";
        var devices = AdbDevicesParser.Parse(output);
        Assert.Equal(2, devices.Count);
        var aaa = devices.Single(d => d.Serial == "AAA");
        Assert.Equal(DeviceState.Device, aaa.State);
        Assert.Equal("Pixel 7", aaa.Model);
        Assert.Equal(new[] { "AAA", "BBB" }, devices.Select(d => d.Serial).ToArray());
    }

    [Fact]
    public void Parser_reads_real_output_and_drops_the_emulator()
    {
        var device = Assert.Single(AdbDevicesParser.Parse(RealOutput));
        Assert.Equal("J7Z5T8MVS4PNFIRS", device.Serial);
        Assert.Equal("22071212AG", device.Model);
        Assert.Equal(DeviceState.Device, device.State);
    }

    [Fact]
    public void Same_physical_phone_over_usb_and_wifi_are_two_transports_with_two_serials()
    {
        var devices = AdbDevicesParser.Parse("List of devices attached\nJ7Z5T8MVS4PNFIRS device model:22071212AG\n192.168.1.20:41235 device model:22071212AG\n");
        Assert.Equal(2, devices.Count);
        Assert.Equal(DeviceKind.Usb, devices[0].Kind);
        Assert.Equal(DeviceKind.Wireless, devices[1].Kind);
    }
}
