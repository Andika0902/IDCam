using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

/// <summary>
/// Connect Wi-Fi ketika mDNS menemukan lebih dari satu endpoint, dan Disconnect saat perangkat hilang di tengah operasi. DeviceMonitor, WifiConnectionService
/// dan DeviceConnectionService asli dengan IAdbClient buatan tes: ini membuktikan logika dan urutan perintah, BUKAN perilaku adb.exe atau ponsel sungguhan.
/// </summary>
public class DeviceConnectionMultiEndpointTests
{
    private sealed class Rig
    {
        public FakeAdbClient Client { get; } = new();
        public DeviceMonitor Monitor { get; }
        public DeviceConnectionService Service { get; }
        public HashSet<string> Up { get; } = new();                  // serial Wi-Fi yang "device" menurut adb buatan
        public HashSet<AdbEndpoint> Reachable { get; } = new();      // endpoint yang benar-benar naik bila di-connect

        public Rig()
        {
            Monitor = new DeviceMonitor(Client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
            var wifi = new WifiConnectionService(Client, Monitor, NullLogger<WifiConnectionService>.Instance, (_, _) => Task.CompletedTask);
            Service = new DeviceConnectionService(Client, Monitor, wifi, NullLogger<DeviceConnectionService>.Instance);
            Client.Devices = () => Up.Select(s => new AdbDevice(s, DeviceState.Device, "22071212AG")).ToList();
            Client.OnConnect = e => { if (Reachable.Contains(e)) Up.Add(e.ToString()); };
            Client.OnDisconnect = e => Up.Remove(e.ToString());
        }
    }

    private static AdbEndpoint Ep(string text) { Assert.True(AdbEndpoint.TryParse(text, out var e)); return e; }

    [Fact]
    public async Task Endpoint_pertama_gagal_connect_endpoint_kedua_tetap_dicoba_dan_berhasil()
    {
        var rig = new Rig();
        var first = Ep("192.168.1.10:40001");
        var second = Ep("192.168.1.20:41235");
        rig.Client.Mdns = () => new[] { second, first };             // urutan mDNS acak; layanan mengurutkan sendiri
        rig.Client.ConnectError = (e, _) => e == first ? new AdbException(AdbErrorKind.Timeout, "gagal") : null;
        rig.Reachable.Add(second);

        var result = await rig.Service.ConnectAsync(default);

        Assert.True(result.Success);
        Assert.Equal(DeviceConnectionOutcome.Connected, result.Outcome);
        Assert.Equal(2, rig.Client.Calls.Count(c => c == "connect"));
        Assert.Equal(second, Assert.Single(rig.Client.Connected));
    }

    [Fact]
    public async Task Endpoint_pertama_tersambung_di_adb_tetapi_tidak_pernah_device_lanjut_ke_endpoint_berikutnya()
    {
        var rig = new Rig();
        var stale = Ep("192.168.1.10:40001");                        // mis. ponsel lain yang belum dipairing
        var mine = Ep("192.168.1.20:41235");
        rig.Client.Mdns = () => new[] { stale, mine };
        rig.Reachable.Add(mine);                                     // stale: "connect" kembali tanpa error, tetapi tidak pernah muncul sebagai device

        var result = await rig.Service.ConnectAsync(default);

        Assert.True(result.Success);
        Assert.Equal(new[] { stale, mine }, rig.Client.Connected);
        Assert.Equal(mine.ToString(), Assert.Single(rig.Monitor.Current.Devices).Device.Serial);
    }

    [Fact]
    public async Task Semua_endpoint_gagal_hasilnya_Failed_memakai_pesan_kandidat_pertama_dan_jumlah_percobaan_dibatasi()
    {
        var rig = new Rig();
        var endpoints = Enumerable.Range(1, 6).Select(i => Ep($"192.168.1.{i}:4000{i}")).ToArray();
        rig.Client.Mdns = () => endpoints;
        rig.Client.ConnectError = (e, _) => new AdbException(AdbErrorKind.Timeout, $"gagal {e}");

        var result = await rig.Service.ConnectAsync(default);

        Assert.False(result.Success);
        Assert.Equal(DeviceConnectionOutcome.Failed, result.Outcome);
        Assert.Equal(4, rig.Client.Calls.Count(c => c == "connect"));    // batas percobaan
        Assert.Contains(endpoints[0].ToString(), result.Message);
        Assert.DoesNotContain("pair", rig.Client.Calls);
        Assert.DoesNotContain("disconnect", rig.Client.Calls);           // tidak memutus siapa pun, tidak menyentuh pairing
    }

    [Fact]
    public async Task Endpoint_terakhir_yang_dikenal_dicoba_lebih_dulu_dan_kandidat_lain_tidak_disentuh_bila_berhasil()
    {
        var rig = new Rig();
        var other = Ep("192.168.1.10:40000");
        var mine = Ep("192.168.1.20:41235");
        rig.Client.Mdns = () => new[] { other, mine };
        rig.Reachable.Add(mine);
        rig.Up.Add(mine.ToString());
        await rig.Monitor.RefreshAsync();

        var disconnect = await rig.Service.DisconnectAsync(mine.ToString(), default);
        Assert.True(disconnect.Success);
        rig.Client.Connected.Clear();

        var result = await rig.Service.ConnectAsync(default);

        Assert.True(result.Success);
        Assert.Equal(mine, Assert.Single(rig.Client.Connected));         // endpoint terakhir lebih dulu, "other" tidak dicoba
    }

    [Fact]
    public async Task Disconnect_Wifi_bila_adb_gagal_tetapi_perangkat_sudah_hilang_dianggap_sukses()
    {
        var rig = new Rig();
        var mine = Ep("192.168.1.20:41235");
        rig.Up.Add(mine.ToString());
        await rig.Monitor.RefreshAsync();
        rig.Up.Clear();                                                  // perangkat hilang tepat sebelum perintah diproses
        rig.Client.DisconnectError = new AdbException(AdbErrorKind.Timeout, "adb tidak merespons");

        var result = await rig.Service.DisconnectAsync(mine.ToString(), default);

        Assert.True(result.Success);
        Assert.Equal(DeviceConnectionOutcome.AlreadyDisconnected, result.Outcome);
    }

    [Fact]
    public async Task Disconnect_Wifi_bila_adb_gagal_dan_perangkat_masih_ada_tetap_Failed()
    {
        var rig = new Rig();
        var mine = Ep("192.168.1.20:41235");
        rig.Up.Add(mine.ToString());
        await rig.Monitor.RefreshAsync();
        rig.Client.DisconnectError = new AdbException(AdbErrorKind.Timeout, "adb tidak merespons");

        var result = await rig.Service.DisconnectAsync(mine.ToString(), default);

        Assert.False(result.Success);
        Assert.Equal(DeviceConnectionOutcome.Failed, result.Outcome);
    }
}
