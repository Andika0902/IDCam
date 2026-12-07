using IDCam.Adb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Adb.Tests;

public class WifiConnectionServiceTests
{
    private const string Code = "123456";

    private static AdbEndpoint Ep(string text)
    {
        Assert.True(AdbEndpoint.TryParse(text, out var ep));
        return ep;
    }

    private sealed class Rig
    {
        public FakeAdbClient Client { get; } = new();
        public DeviceMonitor Monitor { get; }
        public CapturingLogger<WifiConnectionService> Log { get; } = new();
        public ListProgress Progress { get; } = new();
        public WifiConnectionService Service { get; }
        public bool WifiUp { get; set; }
        public string WifiSerial { get; set; } = "192.168.1.20:41235";   // serial adb mengikuti endpoint yang benar-benar disambungkan
        public bool UsbUp { get; set; }

        public Rig(Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            Monitor = new DeviceMonitor(Client, NullLogger<DeviceMonitor>.Instance, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
            Service = new WifiConnectionService(Client, Monitor, Log, delay ?? ((_, _) => Task.CompletedTask));
            Client.Props = _ => new DeviceProps("Xiaomi", "22071212AG", "15", 35, "J7Z5T8MVS4PNFIRS");
            Client.Devices = () =>
            {
                var list = new List<AdbDevice>();
                if (UsbUp) list.Add(new AdbDevice("J7Z5T8MVS4PNFIRS", DeviceState.Device, "22071212AG"));
                if (WifiUp) list.Add(new AdbDevice(WifiSerial, DeviceState.Device, "22071212AG"));
                return list;
            };
            Client.OnConnect = ep => { WifiUp = true; WifiSerial = ep.ToString(); };
            Client.OnDisconnect = _ => WifiUp = false;
        }

        public string AllLogged => string.Join("\n", Log.Messages) + "\n" + string.Join("\n", Progress.Items.Select(p => p.Message));
    }

    // ===== Metode 1: pairing + connect =====

    [Fact]
    public async Task Pair_success_discovers_the_real_connect_port_then_connects_and_verifies()
    {
        var rig = new Rig();
        rig.Client.Mdns = () => new[] { Ep("192.168.1.77:40001"), Ep("192.168.1.20:41235") };

        var result = await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);

        Assert.True(result.Success);
        Assert.Equal("192.168.1.20:41235", result.Endpoint!.Value.ToString());
        Assert.Equal(new[] { "pair", "mdns", "connect" }, rig.Client.Calls.ToArray());
        Assert.Equal("192.168.1.20:41235", Assert.Single(rig.Client.Connected).ToString());   // BUKAN port pairing 37123
        Assert.Equal(Code, rig.Client.Paired[0].Code);
        Assert.Contains(
            rig.Monitor.Current.Devices,
            d => d.Device.Serial == "192.168.1.20:41235");
    }

    [Fact]
    public async Task Each_stage_is_reported_separately()
    {
        var rig = new Rig();
        rig.Client.Mdns = () => new[] { Ep("192.168.1.20:41235") };
        await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);

        var stages = rig.Progress.Items.Where(p => p.Status == WifiStageStatus.Succeeded).Select(p => p.Stage).ToArray();
        Assert.Equal(new[] { WifiStage.Pairing, WifiStage.DiscoveringPort, WifiStage.Verifying }, stages);
        Assert.Contains(
            rig.Progress.Items,
            p => p.Stage == WifiStage.Connecting &&
                 p.Status == WifiStageStatus.Running);
    }

    [Fact]
    public async Task Pair_success_without_mdns_asks_for_manual_port_and_does_not_guess_pairing_port()
    {
        var rig = new Rig();
        var result = await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);

        Assert.False(result.Success);
        Assert.True(result.NeedsManualPort);
        Assert.Empty(rig.Client.Connected);        // tidak mengasumsikan port pairing = port koneksi
        Assert.Equal(new[] { "pair", "mdns" }, rig.Client.Calls.ToArray());
    }

    [Fact]
    public async Task Mdns_endpoint_on_another_ip_is_ignored()
    {
        var rig = new Rig();
        rig.Client.Mdns = () => new[] { Ep("192.168.1.99:40001") };
        var result = await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);
        Assert.True(result.NeedsManualPort);
        Assert.Empty(rig.Client.Connected);
    }

    [Fact]
    public async Task Failed_pairing_never_leaks_the_code_anywhere()
    {
        var rig = new Rig();
        rig.Client.PairError = new AdbException(AdbErrorKind.CommandFailed, "Kode pairing salah atau sudah kedaluwarsa.");

        var result = await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);

        Assert.False(result.Success);
        Assert.Equal(new[] { "pair" }, rig.Client.Calls.ToArray());   // berhenti: tidak lanjut mDNS/connect
        Assert.DoesNotContain(Code, result.Message);
        Assert.DoesNotContain(Code, rig.AllLogged);
        Assert.Equal(WifiStageStatus.Failed, rig.Progress.Items.Last(p => p.Stage == WifiStage.Pairing).Status);
    }

    [Fact]
    public async Task Successful_flow_logs_and_reports_no_code_and_no_address()
    {
        var rig = new Rig();
        rig.Client.Mdns = () => new[] { Ep("192.168.1.20:41235") };
        await rig.Service.PairAndConnectAsync(Ep("192.168.1.20:37123"), Code, rig.Progress, default);
        Assert.DoesNotContain(Code, rig.AllLogged);
        Assert.DoesNotContain("192.168.1.20", string.Join("\n", rig.Log.Messages));   // alamat tidak masuk log
    }

    // ===== connect =====

    [Fact]
    public async Task Connect_success_is_verified_as_device_in_adb()
    {
        var rig = new Rig();
        var result = await rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, default);
        Assert.True(result.Success);
        Assert.Equal("Tersambung lewat Wi-Fi.", result.Message);
        Assert.Equal(WifiStageStatus.Succeeded, rig.Progress.Items.Last().Status);
    }

    [Fact]
    public async Task Connect_failure_is_reported_and_not_verified()
    {
        var rig = new Rig();
        rig.Client.ConnectError = (_, _) => new AdbException(AdbErrorKind.CommandFailed, "Tidak dapat tersambung.");
        var result = await rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, default);
        Assert.False(result.Success);
        Assert.Equal("Tidak dapat tersambung.", result.Message);
        Assert.Equal(0, rig.Client.ListCalls);   // tidak ada verifikasi karena connect gagal
    }

    [Fact]
    public async Task Connect_that_returns_ok_but_device_never_appears_is_not_a_success()
    {
        var rig = new Rig();
        rig.Client.OnConnect = _ => { };   // adb connect "berhasil" tetapi perangkat tidak pernah muncul
        var result = await rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, default);
        Assert.False(result.Success);
        Assert.Contains("belum muncul", result.Message);
    }

    [Fact]
    public async Task Connect_that_appears_unauthorized_asks_user_to_approve_on_phone()
    {
        var rig = new Rig();
        rig.Client.Devices = () => new[] { new AdbDevice("192.168.1.20:41235", DeviceState.Unauthorized) };
        var result = await rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, default);
        Assert.False(result.Success);
        Assert.Contains("izin", result.Message);
    }

    [Fact]
    public async Task Connect_timeout_is_reported_as_failure_not_exception()
    {
        var rig = new Rig();
        rig.Client.ConnectError = (_, _) => new AdbException(AdbErrorKind.Timeout, "adb tidak merespons tepat waktu.");
        var result = await rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, default);
        Assert.False(result.Success);
        Assert.Contains("tidak merespons", result.Message);
    }

    [Fact]
    public async Task Cancellation_stops_verification_with_OperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        var rig = new Rig((_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        rig.Client.OnConnect = _ => { };   // tidak pernah terverifikasi, sehingga perulangan menunggu
        await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Service.ConnectAsync(Ep("192.168.1.20:41235"), rig.Progress, cts.Token));
    }

    // ===== Putuskan koneksi =====

    [Fact]
    public async Task Disconnect_drops_only_wifi_transports_and_leaves_usb()
    {
        var rig = new Rig { UsbUp = true, WifiUp = true };
        await rig.Monitor.RefreshAsync();

        var result = await rig.Service.DisconnectAsync(rig.Progress, default);

        Assert.True(result.Success);
        Assert.Equal("192.168.1.20:41235", Assert.Single(rig.Client.Disconnected).ToString());
        Assert.True(rig.UsbUp);
        Assert.Single(rig.Monitor.Current.Devices);
        Assert.Equal("J7Z5T8MVS4PNFIRS", rig.Monitor.Current.ActiveSerial);
    }

    [Fact]
    public async Task Disconnect_with_no_wifi_connection_reports_it()
    {
        var rig = new Rig { UsbUp = true };
        await rig.Monitor.RefreshAsync();
        var result = await rig.Service.DisconnectAsync(rig.Progress, default);
        Assert.False(result.Success);
        Assert.Empty(rig.Client.Disconnected);
    }

    [Fact]
    public async Task Disconnect_skips_mdns_serials_but_says_so()
    {
        var rig = new Rig();
        rig.Client.Devices = () => new[] { new AdbDevice("adb-ABC-xyz._adb-tls-connect._tcp", DeviceState.Device, "22071212AG") };
        await rig.Monitor.RefreshAsync();
        var result = await rig.Service.DisconnectAsync(rig.Progress, default);
        Assert.True(result.Success);
        Assert.Empty(rig.Client.Disconnected);
        Assert.Contains("Debugging nirkabel", result.Message);
    }

    // ===== Arsitektur: Wireless Debugging ada, aktivasi ADB TCP/IP (IP only) tidak ada =====

    [Fact]
    public void No_ip_only_or_tcpip_activation_api_remains_anywhere()
    {
        var types = new[] { typeof(IAdbClient), typeof(AdbClient), typeof(IWifiConnectionService), typeof(WifiConnectionService) };
        var banned = new[] { "TcpIp", "WifiAddress", "EnableFromUsb", "ReadingAddress", "EnablingTcpIp" };
        bool IsBanned(string name) => banned.Any(b => name.Contains(b, StringComparison.OrdinalIgnoreCase));

        var methods = types.SelectMany(t => t.GetMethods()).Select(m => m.Name).Distinct().ToList();
        var stages = Enum.GetNames<WifiStage>();

        // Wireless Debugging masih ada (pemeriksaan tidak boleh lolos hanya karena daftar kosong).
        Assert.Contains("PairAsync", methods);
        Assert.Contains("DiscoverConnectEndpointsAsync", methods);
        Assert.Contains("PairAndConnectAsync", methods);
        Assert.Contains("Pairing", stages);
        Assert.Contains("DiscoveringPort", stages);

        // Predikat harus benar-benar mengenali nama khusus IP only.
        Assert.Contains(new[] { "EnableTcpIpAsync", "GetWifiAddressAsync", "EnableFromUsbAsync" }, IsBanned);

        // Seluruh nama method dan seluruh nilai enum bebas dari aktivasi TCP/IP.
        Assert.DoesNotContain(methods, IsBanned);
        Assert.DoesNotContain(stages, IsBanned);
    }

    [Fact]
    public void The_pairing_flow_takes_a_pairing_endpoint_and_a_code_and_the_connect_flow_takes_a_connection_endpoint()
    {
        var pair = typeof(IWifiConnectionService).GetMethod("PairAndConnectAsync")!;
        Assert.Equal(typeof(AdbEndpoint), pair.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(string), pair.GetParameters()[1].ParameterType);

        var connect = typeof(IWifiConnectionService).GetMethod("ConnectAsync")!;
        Assert.Equal(typeof(AdbEndpoint), connect.GetParameters()[0].ParameterType);
    }
}
