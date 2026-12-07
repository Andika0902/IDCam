namespace IDCam.Adb;

public enum DeviceStatusKind { Neutral, Ok, Warn, Error }

/// <summary>Aksi yang ditawarkan tombol koneksi di panel Perangkat. Disconnect hanya bila adb sudah mengonfirmasi transport berstatus "device".</summary>
public enum DeviceConnectionAction { Connect, Disconnect }

/// <summary>Seluruh teks kartu perangkat dan area preview. Record: dua snapshot yang sama menghasilkan view yang sama, sehingga UI tidak perlu diperbarui.</summary>
public sealed record DeviceStatusView(
    string Title,
    string Subtitle,
    string StatusText,
    string StatusHint,
    DeviceStatusKind Kind,
    bool CanDisconnect,
    DeviceConnectionAction ConnectionAction = DeviceConnectionAction.Connect);

public static class DeviceStatusPresenter
{
    public const string NoDeviceTitle = "Belum ada ponsel";
    public const string NoDeviceSubtitle = "USB dan Wi-Fi";

    public static DeviceStatusView Present(DeviceSnapshot snapshot)
    {
        switch (snapshot.Status)
        {
            case AdbStatus.Unknown:
                return Empty("Memeriksa adb…", string.Empty, DeviceStatusKind.Neutral);
            case AdbStatus.NotFound:
                return Empty("adb tidak ditemukan",
                    "Pasang Android platform-tools, atau letakkan adb.exe di folder tools\\platform-tools di samping IDCam.exe.",
                    DeviceStatusKind.Error);
            case AdbStatus.Failed:
                return Empty("adb tidak merespons", "Mencoba lagi otomatis.", DeviceStatusKind.Warn);
        }

        var active = snapshot.Active;
        if (active is null)
            return Empty("Hubungkan ponsel Anda",
                "Dengan kabel USB dan USB debugging aktif, atau lewat Wi-Fi (buka Pengaturan).", DeviceStatusKind.Neutral);

        var device = active.Device;
        var connection = DeviceLabels.ConnectionLabel(device.Kind);
        var title = DeviceLabels.Name(active);
        var canDisconnect = device.IsWireless && AdbEndpoint.TryParse(device.Serial, out _);

        (string Word, string Text, string Hint, DeviceStatusKind Kind) s = active.Readiness switch
        {
            StreamReadiness.Checking => ("Memeriksa", "Memeriksa ponsel…", string.Empty, DeviceStatusKind.Neutral),
            StreamReadiness.NotAuthorized => ("Menunggu izin", "Menunggu izin di ponsel",
                "Setujui dialog \"Izinkan debugging USB?\" di layar ponsel.", DeviceStatusKind.Warn),
            StreamReadiness.Offline => ("Offline", "Ponsel offline",
                "Cabut lalu colok kembali kabel, atau matikan dan nyalakan lagi USB debugging.", DeviceStatusKind.Warn),
            StreamReadiness.UnsupportedAndroid => ("Android terlalu lama", "Versi Android terlalu lama",
                $"Android {active.Props!.AndroidRelease} (API {active.Props.ApiLevel}). Sumber kamera membutuhkan Android 12 (API 31) atau lebih baru.",
                DeviceStatusKind.Error),
            StreamReadiness.Ready => ("Terhubung", "Ponsel terhubung",
                $"Android {active.Props!.AndroidRelease}. Siap: tekan Nyalakan kamera.", DeviceStatusKind.Ok),
            _ => ("Tidak dapat dipakai", "Ponsel tidak dapat dipakai",
                device.State == DeviceState.NoPermissions
                    ? "Izin USB bermasalah; periksa driver USB ponsel."
                    : "Keluar dari mode recovery/bootloader, atau coba sambung ulang.", DeviceStatusKind.Error)
        };

        // Tombol menampilkan Disconnect hanya bila adb melaporkan transport ini "device". Offline/menunggu izin/connecting belum terhubung: tetap Connect.
        var action = device.State == DeviceState.Device ? DeviceConnectionAction.Disconnect : DeviceConnectionAction.Connect;
        return new DeviceStatusView(title, $"{connection} · {s.Word}", s.Text, s.Hint, s.Kind, canDisconnect, action);
    }

    private static DeviceStatusView Empty(string text, string hint, DeviceStatusKind kind)
        => new(NoDeviceTitle, NoDeviceSubtitle, text, hint, kind, CanDisconnect: false);
}
