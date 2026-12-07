using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

/// <summary>
/// Connect/Disconnect per transport memakai DeviceMonitor dan DeviceConnectionService asli dengan IAdbClient buatan tes (tanpa ponsel).
/// Ini membuktikan logika dan urutan perintah adb, BUKAN perilaku adb.exe atau ponsel sungguhan.
/// </summary>
public class DeviceConnectionServiceTests
{
    private const string UsbSerial = "J7Z5T8MVS4PNFIRS";
    private const string WifiSerial = "192.168.1.20:41235";

    private sealed class Rig
    {
        public FakeAdbClient Client { get; } = new();
        public DeviceMonitor Monitor { get; }
        public DeviceConnectionService Service { get; }
        public bool UsbUp { get; set; }
        public bool WifiUp { get; set; }
        public DeviceState WifiState { get; set; } = DeviceState.Device;
        public bool DisconnectFailure { set => Client.DisconnectError = value ? new AdbException(AdbErrorKind.Timeout, "adb tidak merespons saat memutus koneksi.") : null; }

        public Rig()
        {
            Monitor = new DeviceMonitor(Client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
            var wifi = new WifiConnectionService(Client, Monitor, NullLogger<WifiConnectionService>.Instance, (_, _) => Task.CompletedTask);
            Service = new DeviceConnectionService(Client, Monitor, wifi, NullLogger<DeviceConnectionService>.Instance);
            Client.Props = _ => new DeviceProps("Xiaomi", "22071212AG", "15", 35, UsbSerial);   // HP yang sama: satu ro.serialno
            Client.Devices = () =>
            {
                var list = new List<AdbDevice>();
                if (UsbUp) list.Add(new AdbDevice(UsbSerial, DeviceState.Device, "22071212AG"));
                if (WifiUp) list.Add(new AdbDevice(WifiSerial, WifiState, "22071212AG"));
                return list;
            };
            Client.OnConnect = _ => WifiUp = true;
            Client.OnDisconnect = _ => WifiUp = false;
        }
    }

    private static AdbEndpoint Ep(string text) { Assert.True(AdbEndpoint.TryParse(text, out var e)); return e; }

    [Fact]
    public async Task Connect_berhasil_hanya_setelah_adb_melaporkan_perangkat_device()
    {
        var rig = new Rig { WifiState = DeviceState.Unauthorized };
        rig.Client.Mdns = () => new[] { Ep(WifiSerial) };

        var pending = await rig.Service.ConnectAsync(default);
        Assert.False(pending.Success);                                   // connect berhasil di adb, tetapi belum "device": belum terhubung
        Assert.NotEqual(DeviceConnectionOutcome.Connected, pending.Outcome);

        rig.WifiState = DeviceState.Device;
        var ok = await rig.Service.ConnectAsync(default);
        Assert.True(ok.Success);
        Assert.Equal(DeviceConnectionOutcome.Connected, ok.Outcome);
    }

    [Fact]
    public async Task Connect_tanpa_perangkat_dan_tanpa_mDNS_gagal_tanpa_meminta_input_dan_tanpa_perintah_adb_connect()
    {
        var rig = new Rig();
        var result = await rig.Service.ConnectAsync(default);
        Assert.False(result.Success);
        Assert.Equal(DeviceConnectionOutcome.NotAvailable, result.Outcome);
        Assert.DoesNotContain("connect", rig.Client.Calls);
    }

    [Fact]
    public async Task Connect_memakai_endpoint_hasil_mDNS_tanpa_mengisi_ulang_dan_tidak_membuat_entri_ganda()
    {
        var rig = new Rig();
        rig.Client.Mdns = () => new[] { Ep(WifiSerial) };
        var result = await rig.Service.ConnectAsync(default);
        Assert.True(result.Success);
        Assert.Equal(WifiSerial, Assert.Single(rig.Client.Connected).ToString());
        Assert.Single(rig.Monitor.Current.Devices);
    }

    [Fact]
    public async Task Disconnect_Wifi_hanya_memutus_endpoint_itu_dan_tidak_mengganggu_USB()
    {
        var rig = new Rig { UsbUp = true, WifiUp = true };
        await rig.Monitor.RefreshAsync();
        Assert.Equal(UsbSerial, rig.Monitor.Current.ActiveSerial);        // prioritas USB untuk HP yang sama

        var result = await rig.Service.DisconnectAsync(WifiSerial, default);

        Assert.True(result.Success);
        Assert.Equal(WifiSerial, Assert.Single(rig.Client.Disconnected).ToString());   // hanya endpoint itu, bukan "disconnect semua"
        Assert.True(rig.UsbUp);
        Assert.Equal(UsbSerial, Assert.Single(rig.Monitor.Current.Devices).Device.Serial);
        Assert.Equal(DeviceState.Device, rig.Monitor.Current.Active!.Device.State);
    }

    [Fact]
    public async Task Disconnect_USB_tidak_memanggil_adb_dan_tidak_menghapus_Wifi_yang_tersimpan()
    {
        var rig = new Rig { UsbUp = true, WifiUp = true };
        await rig.Monitor.RefreshAsync();

        var result = await rig.Service.DisconnectAsync(UsbSerial, default);

        Assert.True(result.Success);
        Assert.DoesNotContain(
            rig.Client.Disconnected,
            e => e.ToString() == WifiSerial);                            // tidak ada adb disconnect sama sekali
        Assert.DoesNotContain("disconnect", rig.Client.Calls);
        Assert.True(rig.WifiUp);                                          // koneksi/konfigurasi Wi-Fi utuh
        var remaining = Assert.Single(rig.Monitor.Current.Devices);
        Assert.Equal(WifiSerial, remaining.Device.Serial);                // fallback Wi-Fi yang sudah ada tetap bekerja
        Assert.Equal(WifiSerial, rig.Monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task USB_yang_dilepas_tetap_tersembunyi_sampai_Connect_atau_dicabut_lalu_dicolok_lagi()
    {
        var rig = new Rig { UsbUp = true };
        await rig.Monitor.RefreshAsync();
        await rig.Service.DisconnectAsync(UsbSerial, default);
        await rig.Monitor.RefreshAsync();
        Assert.DoesNotContain(
            rig.Monitor.Current.Devices,
            _ => true);                        // polling berikutnya tidak memunculkannya lagi sendiri

        rig.UsbUp = false;                                                // dicabut
        await rig.Monitor.RefreshAsync();
        rig.UsbUp = true;                                                 // dicolok lagi: otomatis tersedia
        await rig.Monitor.RefreshAsync();
        Assert.Equal(UsbSerial, rig.Monitor.Current.ActiveSerial);

        await rig.Service.DisconnectAsync(UsbSerial, default);
        var connect = await rig.Service.ConnectAsync(default);            // Connect memunculkan lagi tanpa mencabut
        Assert.True(connect.Success);
        Assert.Equal(UsbSerial, rig.Monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task USB_dicabut_saat_Disconnect_diproses_dianggap_sukses_tanpa_error()
    {
        var rig = new Rig { UsbUp = true };
        await rig.Monitor.RefreshAsync();
        rig.UsbUp = false;                                                // dicabut sebelum tombol sempat diproses; snapshot masih lama
        var result = await rig.Service.DisconnectAsync(UsbSerial, default);
        Assert.True(result.Success);
        Assert.DoesNotContain(
            rig.Monitor.Current.Devices,
            _ => true);
    }

    [Fact]
    public async Task Disconnect_perangkat_yang_sudah_tidak_ada_idempoten()
    {
        var rig = new Rig();
        var result = await rig.Service.DisconnectAsync(WifiSerial, default);
        Assert.True(result.Success);
        Assert.Equal(DeviceConnectionOutcome.AlreadyDisconnected, result.Outcome);
        Assert.DoesNotContain("disconnect", rig.Client.Calls);
    }

    [Fact]
    public async Task Disconnect_Wifi_gagal_dilaporkan_dan_perangkat_tetap_terhubung()
    {
        var rig = new Rig { WifiUp = true, DisconnectFailure = true };
        await rig.Monitor.RefreshAsync();
        var result = await rig.Service.DisconnectAsync(WifiSerial, default);
        Assert.False(result.Success);
        Assert.Equal(DeviceConnectionOutcome.Failed, result.Outcome);
        Assert.Single(rig.Monitor.Current.Devices);
    }

    [Fact]
    public async Task Klik_ganda_saat_operasi_berjalan_ditolak_Busy_dan_tidak_menggandakan_perintah()
    {
        var rig = new Rig { WifiUp = true };
        await rig.Monitor.RefreshAsync();
        var gate = new TaskCompletionSource();
        rig.Client.OnDisconnect = _ => { gate.Task.Wait(3000); rig.WifiUp = false; };

        var first = Task.Run(() => rig.Service.DisconnectAsync(WifiSerial, default));
        await Task.Delay(100);
        var second = await rig.Service.DisconnectAsync(WifiSerial, default);
        var third = await rig.Service.ConnectAsync(default);
        gate.SetResult();
        await first;

        Assert.Equal(DeviceConnectionOutcome.Busy, second.Outcome);
        Assert.Equal(DeviceConnectionOutcome.Busy, third.Outcome);
        Assert.Single(rig.Client.Disconnected);
    }

    [Fact]
    public async Task Reconnect_berulang_tidak_membuat_entri_atau_koneksi_ganda()
    {
        var rig = new Rig { WifiUp = true };
        rig.Client.Mdns = () => new[] { Ep(WifiSerial) };
        await rig.Monitor.RefreshAsync();
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await rig.Service.DisconnectAsync(WifiSerial, default)).Success);
            Assert.True((await rig.Service.ConnectAsync(default)).Success);
            Assert.Single(rig.Monitor.Current.Devices);
        }
        // Setelah Disconnect pertama, Connect memakai endpoint terakhir (tanpa mDNS dan tanpa meminta input).
        Assert.Equal(3, rig.Client.Connected.Count);
        Assert.All(rig.Client.Connected, e => Assert.Equal(WifiSerial, e.ToString()));
    }

    [Fact]
    public async Task Tidak_pernah_memutus_semua_perangkat_atau_menghentikan_server_adb()
    {
        var rig = new Rig { UsbUp = true, WifiUp = true };
        await rig.Monitor.RefreshAsync();
        await rig.Service.DisconnectAsync(WifiSerial, default);
        await rig.Service.DisconnectAsync(UsbSerial, default);
        await rig.Service.ConnectAsync(default);
        Assert.DoesNotContain("pair", rig.Client.Calls);                  // pairing tidak disentuh
        Assert.All(rig.Client.Disconnected, e => Assert.Equal(WifiSerial, e.ToString()));
    }

    [Fact]
    public void Presenter_menampilkan_Disconnect_hanya_bila_adb_mengonfirmasi_device()
    {
        MonitoredDevice Make(DeviceState state) => new(new AdbDevice(UsbSerial, state), new DeviceProps("X", "Y", "15", 35),
            state == DeviceState.Device ? StreamReadiness.Ready : DeviceReadiness.Evaluate(new AdbDevice(UsbSerial, state), null));
        DeviceConnectionAction Action(DeviceState state)
            => DeviceStatusPresenter.Present(new DeviceSnapshot(AdbStatus.Ready, new[] { Make(state) }, UsbSerial)).ConnectionAction;

        Assert.Equal(DeviceConnectionAction.Disconnect, Action(DeviceState.Device));
        Assert.Equal(DeviceConnectionAction.Connect, Action(DeviceState.Unauthorized));
        Assert.Equal(DeviceConnectionAction.Connect, Action(DeviceState.Offline));
        Assert.Equal(DeviceConnectionAction.Connect, Action(DeviceState.Connecting));
        Assert.Equal(DeviceConnectionAction.Connect, DeviceStatusPresenter.Present(DeviceSnapshot.Initial).ConnectionAction);
    }
}
