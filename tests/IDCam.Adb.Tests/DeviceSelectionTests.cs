using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

/// <summary>Daftar syarat pengujian pengguna: hanya perangkat fisik, tanpa emulator, pemilihan otomatis stabil, UI tidak berkedip.</summary>
public class DeviceSelectionTests
{
    private static DeviceMonitor Monitor(FakeAdbClient client)
        => new(client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));

    private static AdbDevice Usb(string serial, DeviceState state = DeviceState.Device, string? model = "22071212AG") => new(serial, state, model);
    private static AdbDevice Wifi(string endpoint = "192.168.1.20:41235", DeviceState state = DeviceState.Device) => new(endpoint, state, "Pixel 7");

    // 1
    [Fact]
    public async Task Usb_phone_is_detected_and_selected_automatically()
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { Usb("J7Z5T8MVS4PNFIRS") } });
        await monitor.RefreshAsync();

        Assert.Equal("J7Z5T8MVS4PNFIRS", monitor.Current.ActiveSerial);
        Assert.NotNull(monitor.Current.StreamTarget);
        var view = DeviceStatusPresenter.Present(monitor.Current);
        Assert.Equal("22071212AG", view.Title);
        Assert.Equal("USB · Terhubung", view.Subtitle);
        Assert.Equal(DeviceStatusKind.Ok, view.Kind);
        Assert.False(view.CanDisconnect);
    }

    // 2
    [Fact]
    public async Task Wifi_phone_is_detected_and_selected_automatically()
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { Wifi() } });
        await monitor.RefreshAsync();

        Assert.Equal("192.168.1.20:41235", monitor.Current.ActiveSerial);
        var view = DeviceStatusPresenter.Present(monitor.Current);
        Assert.Equal("Wi-Fi · Terhubung", view.Subtitle);
        Assert.True(view.CanDisconnect);   // Wireless Debugging: tombol Putuskan tetap ada
    }

    // 3
    [Theory]
    [InlineData("emulator-5554")]
    [InlineData("emulator-5562")]
    [InlineData("EMULATOR-5556")]
    public async Task Online_emulator_is_never_listed(string serial)
    {
        // Lapis monitor harus menyaring walau IAdbClient mengembalikan emulator (tanpa melewati parser).
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { new AdbDevice(serial, DeviceState.Device, "sdk gphone64") } });
        await monitor.RefreshAsync();
        Assert.Empty(monitor.Current.Devices);
        Assert.Null(monitor.Current.ActiveSerial);
        Assert.Empty(AdbDevicesParser.Parse($"List of devices attached\n{serial} device model:sdk_gphone64\n"));
    }

    // 4
    [Theory]
    [InlineData(DeviceState.Offline)]
    [InlineData(DeviceState.Unauthorized)]
    [InlineData(DeviceState.Connecting)]
    [InlineData(DeviceState.Unknown)]
    public async Task Emulator_in_any_state_is_never_listed(DeviceState state)
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { new AdbDevice("emulator-5562", state) } });
        await monitor.RefreshAsync();
        Assert.Empty(monitor.Current.Devices);
        Assert.Equal("Hubungkan ponsel Anda", DeviceStatusPresenter.Present(monitor.Current).StatusText);
    }

    [Theory]
    [InlineData("127.0.0.1:5555", true)]
    [InlineData("localhost:5555", true)]
    [InlineData("[::1]:5555", true)]
    [InlineData("emulator-5554", true)]
    [InlineData("192.168.1.20:41235", false)]
    [InlineData("10.0.0.5:5555", false)]
    [InlineData("J7Z5T8MVS4PNFIRS", false)]
    [InlineData("adb-ABC123-xyz._adb-tls-connect._tcp", false)]
    [InlineData("", false)]
    public void Emulator_serial_detection(string serial, bool expected)
        => Assert.Equal(expected, AdbDevicesParser.IsEmulatorSerial(serial));

    // 5
    [Fact]
    public async Task Usb_phone_with_offline_emulator_shows_only_the_phone()
    {
        const string output = "List of devices attached\nemulator-5562 offline transport_id:25\nJ7Z5T8MVS4PNFIRS device product model:22071212AG device transport_id:10\n";
        var monitor = Monitor(new FakeAdbClient { Devices = () => AdbDevicesParser.Parse(output) });
        await monitor.RefreshAsync();

        var only = Assert.Single(monitor.Current.Devices);
        Assert.Equal("J7Z5T8MVS4PNFIRS", only.Device.Serial);
        Assert.Equal("J7Z5T8MVS4PNFIRS", monitor.Current.ActiveSerial);
        Assert.Equal("22071212AG", DeviceStatusPresenter.Present(monitor.Current).Title);
    }

    // 6
    [Fact]
    public async Task Multiple_physical_phones_are_still_supported()
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { Usb("AAAA1111"), Usb("BBBB2222"), Wifi() } });
        await monitor.RefreshAsync();
        Assert.Equal(3, monitor.Current.Devices.Count);
        Assert.Equal(3, monitor.Current.Devices.Select(d => d.Device.Serial).Distinct().Count());
    }

    // 7
    [Fact]
    public async Task Usb_is_preferred_over_wifi_whatever_order_adb_returns()
    {
        foreach (var wifiFirst in new[] { true, false })
        {
            var monitor = Monitor(new FakeAdbClient
            {
                Devices = () => wifiFirst ? new[] { Wifi(), Usb("ZZZZ9999") } : new[] { Usb("ZZZZ9999"), Wifi() }
            });
            await monitor.RefreshAsync();
            Assert.Equal("ZZZZ9999", monitor.Current.ActiveSerial);
        }
    }

    [Fact]
    public async Task Same_connection_type_is_resolved_by_ordinal_serial()
    {
        foreach (var reversed in new[] { false, true })
        {
            var monitor = Monitor(new FakeAdbClient
            {
                Devices = () => reversed ? new[] { Usb("BBBB2222"), Usb("AAAA1111") } : new[] { Usb("AAAA1111"), Usb("BBBB2222") }
            });
            await monitor.RefreshAsync();
            Assert.Equal("AAAA1111", monitor.Current.ActiveSerial);
        }
    }

    // 8
    [Fact]
    public async Task Selected_device_does_not_change_when_adb_returns_a_different_order_or_a_better_device_appears()
    {
        var mode = 0;
        var client = new FakeAdbClient
        {
            Devices = () => mode switch
            {
                0 => new[] { Wifi() },                                   // awal: hanya Wi-Fi
                1 => new[] { Usb("AAAA1111"), Wifi() },                  // USB muncul
                _ => new[] { Wifi(), Usb("AAAA1111") }                   // urutan adb terbalik
            }
        };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();
        Assert.Equal("192.168.1.20:41235", monitor.Current.ActiveSerial);

        mode = 1;
        await monitor.RefreshAsync();
        Assert.Equal("192.168.1.20:41235", monitor.Current.ActiveSerial);   // yang sedang dipakai dan siap dipertahankan

        mode = 2;
        var changes = 0;
        monitor.Changed += (_, _) => changes++;
        await monitor.RefreshAsync();
        await monitor.RefreshAsync();
        Assert.Equal("192.168.1.20:41235", monitor.Current.ActiveSerial);
        Assert.Equal(0, changes);   // urutan adb berubah tidak menghasilkan pembaruan sama sekali
    }

    // 9
    [Fact]
    public async Task Disconnected_selected_device_is_replaced_by_another_ready_physical_device()
    {
        var aPresent = true;
        var client = new FakeAdbClient { Devices = () => aPresent ? new[] { Usb("AAAA1111"), Usb("BBBB2222") } : new[] { Usb("BBBB2222") } };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();
        Assert.Equal("AAAA1111", monitor.Current.ActiveSerial);

        aPresent = false;
        await monitor.RefreshAsync();
        Assert.Equal("BBBB2222", monitor.Current.ActiveSerial);
        Assert.NotNull(monitor.Current.StreamTarget);
    }

    [Fact]
    public async Task Unready_selection_is_replaced_by_a_ready_device_but_ready_selection_is_kept()
    {
        var bState = DeviceState.Unauthorized;
        var client = new FakeAdbClient { Devices = () => new[] { Usb("AAAA1111", DeviceState.Unauthorized), Usb("BBBB2222", bState) } };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();
        Assert.Equal("AAAA1111", monitor.Current.ActiveSerial);     // tak ada yang siap: tetap deterministik
        Assert.Null(monitor.Current.StreamTarget);                  // tidak pernah dipakai streaming

        bState = DeviceState.Device;
        await monitor.RefreshAsync();
        Assert.Equal("BBBB2222", monitor.Current.ActiveSerial);     // yang siap menggantikan
        Assert.NotNull(monitor.Current.StreamTarget);
    }

    [Fact]
    public void Selector_never_picks_unready_device_over_ready_one()
    {
        var a = new MonitoredDevice(Usb("AAAA1111", DeviceState.Offline), null, StreamReadiness.Offline);
        var b = new MonitoredDevice(Wifi(), null, StreamReadiness.Ready);
        Assert.Equal("192.168.1.20:41235", DeviceSelector.SelectActive(new[] { a, b }, "AAAA1111"));
    }

    // 10
    [Fact]
    public async Task No_physical_device_gives_clear_empty_state()
    {
        var monitor = Monitor(new FakeAdbClient());
        await monitor.RefreshAsync();

        Assert.Empty(monitor.Current.Devices);
        Assert.Null(monitor.Current.Active);
        Assert.Null(monitor.Current.StreamTarget);
        var view = DeviceStatusPresenter.Present(monitor.Current);
        Assert.Equal("Belum ada ponsel", view.Title);
        Assert.Equal("Hubungkan ponsel Anda", view.StatusText);
        Assert.Equal(DeviceStatusKind.Neutral, view.Kind);
        Assert.False(view.CanDisconnect);
    }

    // 11
    [Fact]
    public async Task Repeated_polling_produces_no_ui_updates_at_all()
    {
        const string output = "List of devices attached\nemulator-5562 offline transport_id:25\nJ7Z5T8MVS4PNFIRS device model:22071212AG\n";
        var client = new FakeAdbClient { Devices = () => AdbDevicesParser.Parse(output) };
        var monitor = Monitor(client);
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        await monitor.RefreshAsync();
        var first = DeviceStatusPresenter.Present(monitor.Current);
        for (var i = 0; i < 60; i++)
        {
            await monitor.RefreshAsync();
            Assert.Equal(first, DeviceStatusPresenter.Present(monitor.Current));   // view sama => tidak ada properti yang diubah
        }
        Assert.Equal(1, changes);
        Assert.Equal(1, client.PropsCalls);
    }

    [Fact]
    public async Task Polls_never_overlap_even_when_refresh_is_called_concurrently()
    {
        var client = new FakeAdbClient { ListDelay = TimeSpan.FromMilliseconds(30), Devices = () => new[] { Usb("AAAA1111") } };
        var monitor = Monitor(client);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => monitor.RefreshAsync()));
        Assert.Equal(1, client.MaxConcurrentList);
        Assert.Equal(8, client.ListCalls);
    }

    [Fact]
    public async Task A_single_failed_poll_does_not_blank_the_display()
    {
        var fail = false;
        var client = new FakeAdbClient { Devices = () => fail ? throw new AdbException(AdbErrorKind.Timeout, "x") : new[] { Usb("AAAA1111") } };
        var monitor = Monitor(client);
        await monitor.RefreshAsync();
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        fail = true;
        Assert.Equal(AdbStatus.Failed, await monitor.RefreshAsync());
        Assert.Equal(AdbStatus.Failed, await monitor.RefreshAsync());
        Assert.Equal(AdbStatus.Ready, monitor.Current.Status);          // masih menampilkan keadaan terakhir yang valid
        Assert.Equal("AAAA1111", monitor.Current.ActiveSerial);
        Assert.Equal(0, changes);

        await monitor.RefreshAsync();                                    // kegagalan ketiga beruntun: baru ditampilkan
        Assert.Equal(AdbStatus.Failed, monitor.Current.Status);

        fail = false;
        await monitor.RefreshAsync();
        Assert.Equal(AdbStatus.Ready, monitor.Current.Status);
        Assert.Equal("AAAA1111", monitor.Current.ActiveSerial);
    }

    // 12 (pairing/connect/disconnect diuji di AdbClientTests; di sini jalur discovery Wireless Debugging)
    [Fact]
    public async Task Wireless_debugging_devices_still_work_including_mdns_and_loopback_exclusion()
    {
        const string output = "List of devices attached\n" +
                              "192.168.1.20:41235 device model:Pixel_7\n" +
                              "adb-ABC123-xyz._adb-tls-connect._tcp device model:Pixel_8\n" +
                              "127.0.0.1:5555 device model:BlueStacks\n";
        var monitor = Monitor(new FakeAdbClient { Devices = () => AdbDevicesParser.Parse(output) });
        await monitor.RefreshAsync();

        Assert.Equal(2, monitor.Current.Devices.Count);                          // loopback (emulator) tidak ikut
        Assert.True(monitor.Current.Devices.All(d => d.Device.IsWireless));
        var view = DeviceStatusPresenter.Present(monitor.Current);
        Assert.Equal("Wi-Fi · Terhubung", view.Subtitle);
    }

    [Fact]
    public void Mdns_serial_cannot_be_disconnected_by_endpoint()
    {
        var snapshot = new DeviceSnapshot(AdbStatus.Ready,
            new[] { new MonitoredDevice(new AdbDevice("adb-ABC-xyz._adb-tls-connect._tcp", DeviceState.Device), new DeviceProps("G", "Pixel", "14", 34), StreamReadiness.Ready) },
            "adb-ABC-xyz._adb-tls-connect._tcp");
        Assert.False(DeviceStatusPresenter.Present(snapshot).CanDisconnect);
    }

    [Theory]
    [InlineData(DeviceState.Unauthorized, "USB · Menunggu izin")]
    [InlineData(DeviceState.Offline, "USB · Offline")]
    [InlineData(DeviceState.NoPermissions, "USB · Tidak dapat dipakai")]
    public async Task Unready_physical_device_shows_connection_status_but_is_not_stream_ready(DeviceState state, string subtitle)
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { Usb("AAAA1111", state) } });
        await monitor.RefreshAsync();
        Assert.Equal(subtitle, DeviceStatusPresenter.Present(monitor.Current).Subtitle);
        Assert.Null(monitor.Current.StreamTarget);
    }

    [Fact]
    public async Task Old_android_shows_status_and_is_not_stream_ready()
    {
        var monitor = Monitor(new FakeAdbClient { Devices = () => new[] { Usb("AAAA1111") }, Props = _ => new DeviceProps("X", "Lama", "10", 29) });
        await monitor.RefreshAsync();
        var view = DeviceStatusPresenter.Present(monitor.Current);
        Assert.Equal("USB · Android terlalu lama", view.Subtitle);
        Assert.Null(monitor.Current.StreamTarget);
    }
}
