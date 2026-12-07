using IDCam.Adb;
using IDCam.App.Localization;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>Tombol Connect/Disconnect: teks hanya mengikuti snapshot adb, Disconnect menghentikan sesi dulu, klik ganda tidak menggandakan operasi.</summary>
[Collection("Loc")]
public sealed class DeviceControlViewModelTests : IDisposable
{
    private sealed class FakeConnection : IDeviceConnectionService
    {
        public List<string> Log { get; } = new();
        public TaskCompletionSource? Gate { get; set; }
        public DeviceConnectionResult ConnectResult { get; set; } = new(true, DeviceConnectionOutcome.Connected, "ok");
        public DeviceConnectionResult DisconnectResult { get; set; } = new(true, DeviceConnectionOutcome.Disconnected, "ok");

        public async Task<DeviceConnectionResult> DisconnectAsync(string serial, CancellationToken ct)
        {
            Log.Add("disconnect:" + serial);
            if (Gate is not null) await Gate.Task;
            return DisconnectResult;
        }

        public async Task<DeviceConnectionResult> ConnectAsync(CancellationToken ct)
        {
            Log.Add("connect");
            if (Gate is not null) await Gate.Task;
            return ConnectResult;
        }
    }

    private const string Serial = "J7Z5T8MVS4PNFIRS";
    private readonly FakeConnection _connection = new();
    private readonly List<string> _events;
    private readonly List<string> _notices = new();
    private readonly DeviceControlViewModel _vm;
    private Func<Task> _stop;

    public DeviceControlViewModelTests()
    {
        Loc.SetLanguage(AppLanguage.Indonesian);
        _events = _connection.Log;
        _stop = () => { _events.Add("stop-camera"); return Task.CompletedTask; };
        _vm = new DeviceControlViewModel(_connection, () => _stop(), _notices.Add, NullLogger.Instance);
    }

    public void Dispose() => Loc.SetLanguage(AppLanguage.Indonesian);

    private static (DeviceSnapshot Snapshot, DeviceStatusView View) Connected(DeviceState state = DeviceState.Device)
    {
        var device = new AdbDevice(Serial, state, "22071212AG");
        var props = new DeviceProps("Xiaomi", "22071212AG", "15", 35, Serial);
        var snapshot = new DeviceSnapshot(AdbStatus.Ready, new[] { new MonitoredDevice(device, props, DeviceReadiness.Evaluate(device, props)) }, Serial);
        return (snapshot, DeviceStatusPresenter.Present(snapshot));
    }

    private void ApplyConnected(DeviceState state = DeviceState.Device) { var (s, v) = Connected(state); _vm.Apply(s, v); }

    private void ApplyNone()
    {
        var snapshot = new DeviceSnapshot(AdbStatus.Ready, Array.Empty<MonitoredDevice>());
        _vm.Apply(snapshot, DeviceStatusPresenter.Present(snapshot));
    }

    [Fact]
    public void Tanpa_perangkat_tombol_Connect_dan_dengan_perangkat_device_tombol_Disconnect()
    {
        ApplyNone();
        Assert.False(_vm.IsDisconnectAction);
        Assert.Equal("Sambungkan", _vm.ButtonText);
        Assert.True(_vm.IsEnabled);

        ApplyConnected();
        Assert.True(_vm.IsDisconnectAction);
        Assert.Equal("Putuskan koneksi", _vm.ButtonText);
    }

    [Theory]
    [InlineData(DeviceState.Unauthorized)]
    [InlineData(DeviceState.Offline)]
    [InlineData(DeviceState.Connecting)]
    public void Perangkat_yang_belum_dikonfirmasi_device_tidak_pernah_menampilkan_Disconnect(DeviceState state)
    {
        ApplyConnected(state);
        Assert.False(_vm.IsDisconnectAction);
        Assert.Equal("Sambungkan", _vm.ButtonText);
    }

    [Fact]
    public void Teks_mengikuti_bahasa()
    {
        ApplyConnected();
        Loc.SetLanguage(AppLanguage.English);
        _vm.OnLanguageChanged();
        Assert.Equal("Disconnect", _vm.ButtonText);
    }

    [Fact]
    public void Adb_tidak_ditemukan_menonaktifkan_Connect_tetapi_bukan_Disconnect()
    {
        var snapshot = new DeviceSnapshot(AdbStatus.NotFound, Array.Empty<MonitoredDevice>());
        _vm.Apply(snapshot, DeviceStatusPresenter.Present(snapshot));
        Assert.False(_vm.IsEnabled);
    }

    [Fact]
    public async Task Connect_memanggil_layanan_dan_tombol_baru_berubah_setelah_snapshot_adb_berubah()
    {
        ApplyNone();
        _connection.Gate = new TaskCompletionSource();
        _vm.Command.Execute(null);
        await Task.Delay(50);

        Assert.True(_vm.IsBusy);
        Assert.Equal("Menyambungkan…", _vm.ButtonText);
        Assert.False(_vm.IsEnabled);                         // dikunci selama operasi
        Assert.False(_vm.IsDisconnectAction);                // belum "Connected" sebelum adb mengonfirmasi

        _connection.Gate.SetResult();
        await Task.Delay(50);
        Assert.False(_vm.IsBusy);
        Assert.False(_vm.IsDisconnectAction);                // layanan sukses pun tidak mengubah tombol: hanya snapshot adb yang boleh
        ApplyConnected();
        Assert.True(_vm.IsDisconnectAction);
        Assert.Equal(new[] { "connect" }, _events.ToArray());
    }

    [Fact]
    public async Task Disconnect_menghentikan_sesi_kamera_dulu_baru_memutus_transport_perangkat_aktif()
    {
        ApplyConnected();
        _vm.Command.Execute(null);
        await Task.Delay(50);
        Assert.Equal(new[] { "stop-camera", "disconnect:" + Serial }, _events.ToArray());
    }

    [Fact]
    public async Task Gagal_menghentikan_sesi_membatalkan_pemutusan_transport()
    {
        ApplyConnected();
        _stop = () => throw new InvalidOperationException("boom");
        _vm.Command.Execute(null);
        await Task.Delay(50);
        Assert.DoesNotContain(_events, e => e.StartsWith("disconnect", StringComparison.Ordinal));
        Assert.False(_vm.IsBusy);
        Assert.Contains(_notices, n => n.Length > 0);  // pengguna diberi tahu
    }

    [Fact]
    public async Task Klik_ganda_hanya_menjalankan_satu_operasi()
    {
        ApplyConnected();
        _connection.Gate = new TaskCompletionSource();
        _vm.Command.Execute(null);
        _vm.Command.Execute(null);
        _vm.Command.Execute(null);
        await Task.Delay(50);
        _connection.Gate.SetResult();
        await Task.Delay(50);
        Assert.Single(_events, e => e.StartsWith("disconnect", StringComparison.Ordinal));
        Assert.Single(_events, e => e == "stop-camera");
    }

    [Fact]
    public async Task Kegagalan_ditampilkan_sebagai_pemberitahuan_dan_Busy_tidak()
    {
        ApplyNone();
        _connection.ConnectResult = new DeviceConnectionResult(false, DeviceConnectionOutcome.NotAvailable, "Tidak ada ponsel yang tersedia.");
        _vm.Command.Execute(null);
        await Task.Delay(50);
        Assert.Contains("Tidak ada ponsel yang tersedia.", _notices);

        _notices.Clear();
        _connection.ConnectResult = new DeviceConnectionResult(false, DeviceConnectionOutcome.Busy, "sedang berjalan");
        _vm.Command.Execute(null);
        await Task.Delay(50);
        Assert.DoesNotContain("sedang berjalan", _notices);
    }

    [Fact]
    public void Pesan_layanan_Adb_punya_terjemahan_Inggris()
    {
        Loc.SetLanguage(AppLanguage.English);
        foreach (var message in new[]
                 {
                     "Perangkat sudah terputus.", "Perangkat belum terputus. Coba lagi.", "Koneksi Wi-Fi diputus. Pairing tetap tersimpan.",
                     "Perangkat dilepas dari IDCam. Kabel USB tidak perlu dicabut.", "Perangkat tersambung.", "Perangkat belum siap dipakai.",
                     "Operasi koneksi sedang berjalan.",
                     "Tidak ada ponsel yang tersedia. Colok kabel USB dengan USB debugging aktif, atau aktifkan Debugging nirkabel (buka Pengaturan)."
                 })
            Assert.NotEqual(message, Loc.Translate(message));
    }
}
