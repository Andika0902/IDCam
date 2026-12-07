using IDCam.Adb;
using Xunit;

namespace IDCam.Adb.Tests;

public class AdbDevicesParserTests
{
    [Fact]
    public void Empty_and_header_only_yield_no_devices()
    {
        Assert.Empty(AdbDevicesParser.Parse(null));
        Assert.Empty(AdbDevicesParser.Parse(""));
        Assert.Empty(AdbDevicesParser.Parse("List of devices attached\n\n"));
    }

    [Fact]
    public void Parses_usb_device_with_details()
    {
        var output = "List of devices attached\r\n" +
                     "R58M123ABC             device usb:1-2 product:a54xnsxx model:SM_A546E device:a54x transport_id:3\r\n\r\n";
        var device = Assert.Single(AdbDevicesParser.Parse(output));
        Assert.Equal("R58M123ABC", device.Serial);
        Assert.Equal(DeviceState.Device, device.State);
        Assert.Equal("SM A546E", device.Model);
        Assert.Equal("a54xnsxx", device.Product);
        Assert.Equal("3", device.TransportId);
        Assert.False(device.IsWireless);
    }

    [Fact]
    public void Ignores_daemon_startup_lines()
    {
        var output = "* daemon not running; starting now at tcp:5037\n* daemon started successfully\nList of devices attached\nABC123\tdevice\n";
        var device = Assert.Single(AdbDevicesParser.Parse(output));
        Assert.Equal("ABC123", device.Serial);
    }

    [Theory]
    [InlineData("unauthorized", DeviceState.Unauthorized)]
    [InlineData("offline", DeviceState.Offline)]
    [InlineData("authorizing", DeviceState.Authorizing)]
    [InlineData("recovery", DeviceState.Recovery)]
    [InlineData("bootloader", DeviceState.Bootloader)]
    [InlineData("sideload", DeviceState.Sideload)]
    [InlineData("sesuatu-baru", DeviceState.Unknown)]
    public void Maps_states(string token, DeviceState expected)
    {
        var device = Assert.Single(AdbDevicesParser.Parse($"List of devices attached\nXYZ {token} transport_id:1\n"));
        Assert.Equal(expected, device.State);
    }

    [Fact]
    public void Parses_no_permissions_without_reading_advice_text()
    {
        var output = "List of devices attached\nXYZ789 no permissions (user in plugdev group; are your udev rules wrong?); see [http://developer.android.com/tools/device.html]\n";
        var device = Assert.Single(AdbDevicesParser.Parse(output));
        Assert.Equal(DeviceState.NoPermissions, device.State);
        Assert.Null(device.Model);
    }

    [Fact]
    public void Wireless_devices_are_detected()
    {
        var output = "List of devices attached\n192.168.1.20:5555 device product:x model:Pixel_7 transport_id:5\n" +
                     "adb-ABC123-xyz._adb-tls-connect._tcp device transport_id:6\n";
        var devices = AdbDevicesParser.Parse(output);
        Assert.Equal(2, devices.Count);
        Assert.True(devices[0].IsWireless);
        Assert.True(devices[1].IsWireless);
        Assert.Equal("Pixel 7", devices[0].Model);
    }

    [Fact]
    public void Multiple_devices_keep_order()
    {
        var devices = AdbDevicesParser.Parse("List of devices attached\nAAA device\nBBB unauthorized\nCCC offline\n");
        Assert.Equal(new[] { "AAA", "BBB", "CCC" }, devices.Select(d => d.Serial).ToArray());
    }

    [Fact]
    public void Garbage_lines_are_ignored_not_thrown()
    {
        var devices = AdbDevicesParser.Parse("List of devices attached\nsatukata\n\t\nadb server version (41) doesn't match this client (40); killing...\nOK device\n");
        Assert.Equal("OK", Assert.Single(devices).Serial);
    }

    [Fact]
    public void DisplayName_falls_back_when_model_missing()
    {
        Assert.Equal("Ponsel Android", new AdbDevice("A", DeviceState.Device).DisplayName);
        Assert.Equal("Pixel 7", new AdbDevice("A", DeviceState.Device, "Pixel 7").DisplayName);
    }
}
