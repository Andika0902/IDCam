using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

/// <summary>HP yang sama lewat USB dan Wi-Fi: satu perangkat aktif, USB diprioritaskan, Wi-Fi tidak diputus otomatis, tanpa entri ganda.</summary>
public class DeviceTransportTests
{
    private const string Usb = "J7Z5T8MVS4PNFIRS";
    private const string Wifi = "192.168.1.20:41235";

    private static DeviceMonitor Monitor(FakeAdbClient client)
        => new(client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));

    private static FakeAdbClient Phone(Func<IReadOnlyList<AdbDevice>> devices)
        => new() { Devices = devices, Props = serial => new DeviceProps("Xiaomi", "22071212AG", "15", 35, serial == "OTHER" ? "OTHER-HW" : "J7Z5T8MVS4PNFIRS") };

    [Fact]
    public async Task Same_phone_on_both_transports_prefers_usb_whatever_the_adb_order()
    {
        foreach (var wifiFirst in new[] { true, false })
        {
            var monitor = Monitor(Phone(() => wifiFirst
                ? new[] { new AdbDevice(Wifi, DeviceState.Device), new AdbDevice(Usb, DeviceState.Device) }
                : new[] { new AdbDevice(Usb, DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device) }));
            await monitor.RefreshAsync();
            Assert.Equal(Usb, monitor.Current.ActiveSerial);
        }
    }

    [Fact]
    public async Task Wifi_active_switches_to_usb_when_the_same_phone_is_plugged_in_but_wifi_stays_connected()
    {
        var usbUp = false;
        var client = Phone(() => usbUp
            ? new[] { new AdbDevice(Usb, DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device) }
            : new[] { new AdbDevice(Wifi, DeviceState.Device) });
        var monitor = Monitor(client);

        await monitor.RefreshAsync();
        Assert.Equal(Wifi, monitor.Current.ActiveSerial);

        usbUp = true;
        await monitor.RefreshAsync();
        Assert.Equal(Usb, monitor.Current.ActiveSerial);                              // USB diprioritaskan
        Assert.Contains(
            monitor.Current.Devices,
            d => d.Device.Serial == Wifi);                                              // Wi-Fi TIDAK diputus
        Assert.Empty(client.Disconnected);
    }

    [Fact]
    public async Task Wifi_takes_over_when_usb_is_unplugged_and_usb_returns_when_replugged()
    {
        var usbUp = true;
        var monitor = Monitor(Phone(() => usbUp
            ? new[] { new AdbDevice(Usb, DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device) }
            : new[] { new AdbDevice(Wifi, DeviceState.Device) }));

        await monitor.RefreshAsync();
        Assert.Equal(Usb, monitor.Current.ActiveSerial);

        usbUp = false;
        await monitor.RefreshAsync();
        Assert.Equal(Wifi, monitor.Current.ActiveSerial);
        Assert.NotNull(monitor.Current.StreamTarget);

        usbUp = true;
        await monitor.RefreshAsync();
        Assert.Equal(Usb, monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task No_duplicate_entries_one_active_device_and_distinct_serials()
    {
        var monitor = Monitor(Phone(() => new[]
        {
            new AdbDevice(Usb, DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device), new AdbDevice(Usb, DeviceState.Device)   // serial ganda dari adb
        }));
        await monitor.RefreshAsync();

        Assert.Equal(2, monitor.Current.Devices.Count);
        Assert.Equal(2, monitor.Current.Devices.Select(d => d.Device.Serial).Distinct().Count());
        Assert.Equal(1, monitor.Current.Devices.Count(d => d.Device.Serial == monitor.Current.ActiveSerial));
        Assert.Single(
            monitor.Current.Devices.Select(d => d.PhysicalId).Distinct());   // satu HP fisik
    }

    [Fact]
    public async Task Different_phones_are_not_merged_so_current_wifi_phone_is_kept()
    {
        var usbOtherUp = false;
        var client = Phone(() => usbOtherUp
            ? new[] { new AdbDevice("OTHER", DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device) }
            : new[] { new AdbDevice(Wifi, DeviceState.Device) });
        var monitor = Monitor(client);
        await monitor.RefreshAsync();
        usbOtherUp = true;
        await monitor.RefreshAsync();
        Assert.Equal(Wifi, monitor.Current.ActiveSerial);   // HP lain lewat USB tidak mengambil alih
        Assert.Equal(2, monitor.Current.Devices.Select(d => d.PhysicalId).Distinct().Count());
    }

    [Fact]
    public async Task Usb_transport_not_ready_does_not_steal_selection_from_ready_wifi()
    {
        var monitor = Monitor(Phone(() => new[] { new AdbDevice(Usb, DeviceState.Unauthorized), new AdbDevice(Wifi, DeviceState.Device) }));
        await monitor.RefreshAsync();
        Assert.Equal(Wifi, monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task Emulator_stays_filtered_while_wifi_is_connected()
    {
        var monitor = Monitor(Phone(() => new[]
        {
            new AdbDevice("emulator-5562", DeviceState.Offline), new AdbDevice("127.0.0.1:5555", DeviceState.Device), new AdbDevice(Wifi, DeviceState.Device)
        }));
        await monitor.RefreshAsync();
        Assert.Equal(Wifi, Assert.Single(monitor.Current.Devices).Device.Serial);
    }

    [Fact]
    public void Selector_unit_same_phone_usb_beats_current_wifi()
    {
        var wifi = new MonitoredDevice(new AdbDevice(Wifi, DeviceState.Device), new DeviceProps("X", "M", "15", 35, "HW1"), StreamReadiness.Ready);
        var usb = new MonitoredDevice(new AdbDevice(Usb, DeviceState.Device), new DeviceProps("X", "M", "15", 35, "HW1"), StreamReadiness.Ready);
        Assert.Equal(Usb, DeviceSelector.SelectActive(new[] { wifi, usb }, Wifi));
        Assert.Equal(Usb, DeviceSelector.SelectActive(new[] { usb, wifi }, Usb));
    }

    // ===== Ringkasan Koneksi Wi-Fi =====

    private static DeviceSnapshot Snapshot(params (string Serial, DeviceState State)[] devices)
    {
        var list = devices.Select(d =>
        {
            var dev = new AdbDevice(d.Serial, d.State, "22071212AG");
            var props = d.State == DeviceState.Device ? new DeviceProps("X", "22071212AG", "15", 35, "HW1") : null;
            return new MonitoredDevice(dev, props, DeviceReadiness.Evaluate(dev, props));
        }).ToList();
        return new DeviceSnapshot(AdbStatus.Ready, list, DeviceSelector.SelectActive(list, null));
    }

    [Fact]
    public void Wifi_status_usb_only()
    {
        var view = WifiStatusPresenter.Present(Snapshot((Usb, DeviceState.Device)));
        Assert.Equal("USB", view.ConnectionMode);
        Assert.Equal("-", view.IpAddress);
        Assert.Equal("-", view.Port);
        Assert.Equal("ADB siap", view.AdbStatus);
        Assert.False(view.CanDisconnect);
    }

    [Fact]
    public void Wifi_status_wifi_only_shows_ip_and_port()
    {
        var view = WifiStatusPresenter.Present(Snapshot((Wifi, DeviceState.Device)));
        Assert.Equal("Wi-Fi", view.ConnectionMode);
        Assert.Equal("192.168.1.20", view.IpAddress);
        Assert.Equal("41235", view.Port);
        Assert.True(view.CanDisconnect);
    }

    [Fact]
    public void Wifi_status_both_transports()
    {
        var view = WifiStatusPresenter.Present(Snapshot((Usb, DeviceState.Device), (Wifi, DeviceState.Device)));
        Assert.Equal("USB dan Wi-Fi (USB dipakai)", view.ConnectionMode);
        Assert.Equal("192.168.1.20", view.IpAddress);
        Assert.True(view.CanDisconnect);
    }

    [Fact]
    public void Wifi_status_mdns_serial_has_no_ip_or_disconnect()
    {
        var view = WifiStatusPresenter.Present(Snapshot(("adb-ABC-xyz._adb-tls-connect._tcp", DeviceState.Device)));
        Assert.Equal("Wi-Fi", view.ConnectionMode);
        Assert.Equal("ditemukan otomatis (mDNS)", view.IpAddress);
        Assert.False(view.CanDisconnect);
    }

    [Fact]
    public void Wifi_status_no_device_and_adb_problems()
    {
        Assert.Equal("Belum ada perangkat", WifiStatusPresenter.Present(new DeviceSnapshot(AdbStatus.Ready, Array.Empty<MonitoredDevice>())).ConnectionMode);
        Assert.Equal("ADB tidak ditemukan", WifiStatusPresenter.Present(new DeviceSnapshot(AdbStatus.NotFound, Array.Empty<MonitoredDevice>())).AdbStatus);
        Assert.Equal("ADB tidak merespons", WifiStatusPresenter.Present(new DeviceSnapshot(AdbStatus.Failed, Array.Empty<MonitoredDevice>())).AdbStatus);
        Assert.Equal("Memeriksa ADB…", WifiStatusPresenter.Present(DeviceSnapshot.Initial).AdbStatus);
    }

    [Fact]
    public void Wifi_status_unready_usb_is_not_called_connected()
    {
        var view = WifiStatusPresenter.Present(Snapshot((Usb, DeviceState.Unauthorized)));
        Assert.Equal("USB (belum siap)", view.ConnectionMode);
    }
}
