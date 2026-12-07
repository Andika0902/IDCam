using System.Windows.Input;
using IDCam.Adb;
using IDCam.App.Localization;
using IDCam.App.Mvvm;
using Microsoft.Extensions.Logging;

namespace IDCam.App.ViewModels;

/// <summary>
/// Tombol Connect/Disconnect di panel Perangkat. Teks dan aksi tombol HANYA mengikuti snapshot adb (<see cref="Apply"/>): tombol tidak pernah menampilkan
/// "Disconnect" (terhubung) sebelum adb mengonfirmasi transport berstatus "device". Selama operasi berjalan tombol menampilkan "Menyambungkan…" /
/// "Memutus…" dan dikunci, sehingga klik ganda tidak membuat sesi atau pemutusan ganda.
/// <para>
/// Disconnect menghentikan sesi kamera lebih dulu (<c>stopCamera</c>: senter dimatikan, zoom dikembalikan, decoder dan worker dibuang), baru memutus
/// transport perangkat aktif lewat <see cref="IDeviceConnectionService"/>. Kelas ini tidak bergantung pada WPF.
/// </para>
/// </summary>
public sealed class DeviceControlViewModel : ObservableObject
{
    private enum Busy { None, Connecting, Disconnecting }

    private readonly IDeviceConnectionService _connection;
    private readonly Func<Task> _stopCamera;
    private readonly Action<string> _notice;
    private readonly ILogger _logger;

    private Busy _busy;
    private DeviceConnectionAction _action = DeviceConnectionAction.Connect;
    private AdbStatus _adbStatus = AdbStatus.Unknown;
    private string? _activeSerial;

    public DeviceControlViewModel(IDeviceConnectionService connection, Func<Task> stopCamera, Action<string> notice, ILogger logger)
    {
        _connection = connection;
        _stopCamera = stopCamera;
        _notice = notice;
        _logger = logger;
        Command = new AsyncRelayCommand(RunAsync, ex =>
        {
            _logger.LogError(ex, "Operasi koneksi perangkat gagal tak terduga.");
            _notice(Loc.Base("Cam_ErrDisconnect"));
        });
    }

    public ICommand Command { get; }

    /// <summary>True bila aksi saat ini Disconnect (adb sudah mengonfirmasi perangkat terhubung).</summary>
    public bool IsDisconnectAction => _action == DeviceConnectionAction.Disconnect;

    public bool IsBusy => _busy != Busy.None;

    /// <summary>Connect hanya berguna bila adb tersedia; Disconnect selalu boleh selama perangkat terhubung. Selama operasi berjalan: terkunci.</summary>
    public bool IsEnabled => !IsBusy && (IsDisconnectAction || _adbStatus is AdbStatus.Ready or AdbStatus.Failed);

    public string ButtonText => _busy switch
    {
        Busy.Connecting => Loc.Get("Dev_Connecting"),
        Busy.Disconnecting => Loc.Get("Dev_Disconnecting"),
        _ => Loc.Get(IsDisconnectAction ? "Conn_BtnDisconnect" : "Conn_BtnConnect")
    };

    /// <summary>Dipanggil dari UI thread setiap snapshot perangkat berubah.</summary>
    public void Apply(DeviceSnapshot snapshot, DeviceStatusView view)
    {
        var changed = _action != view.ConnectionAction || _adbStatus != snapshot.Status || _activeSerial != snapshot.ActiveSerial;
        _action = view.ConnectionAction;
        _adbStatus = snapshot.Status;
        _activeSerial = snapshot.ActiveSerial;
        if (changed) NotifyAll();
    }

    public void OnLanguageChanged() => OnPropertyChanged(nameof(ButtonText));

    private async Task RunAsync()
    {
        if (IsBusy) return;
        var disconnect = IsDisconnectAction;
        var serial = _activeSerial;   // perangkat yang dimaksud saat tombol ditekan; snapshot berikutnya tidak mengubah targetnya
        _notice(string.Empty);
        SetBusy(disconnect ? Busy.Disconnecting : Busy.Connecting);
        try
        {
            if (disconnect)
            {
                if (serial is null) return;
                // Sesi kamera dihentikan lebih dulu. Bila gagal berhenti, transport TIDAK diputus di bawah sesi yang masih berjalan.
                await _stopCamera().ConfigureAwait(true);
                var result = await _connection.DisconnectAsync(serial, CancellationToken.None).ConfigureAwait(true);
                if (!result.Success && result.Outcome != DeviceConnectionOutcome.Busy) _notice(result.Message);
            }
            else
            {
                var result = await _connection.ConnectAsync(CancellationToken.None).ConfigureAwait(true);
                if (!result.Success && result.Outcome != DeviceConnectionOutcome.Busy) _notice(result.Message);
            }
        }
        finally
        {
            SetBusy(Busy.None);
        }
    }

    private void SetBusy(Busy busy)
    {
        _busy = busy;
        NotifyAll();
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(IsDisconnectAction));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(ButtonText));
    }
}
