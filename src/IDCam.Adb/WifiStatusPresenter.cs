namespace IDCam.Adb;

/// <summary>Ringkasan bagian "Koneksi Wi-Fi": mode koneksi, alamat IP, port, dan status ADB. Record agar pembaruan hanya terjadi bila isi berubah.</summary>
public sealed record WifiStatusView(string ConnectionMode, string IpAddress, string Port, string AdbStatus, bool CanDisconnect);

public static class WifiStatusPresenter
{
    public static WifiStatusView Present(DeviceSnapshot snapshot)
    {
        var adbStatus = snapshot.Status switch
        {
            AdbStatus.Ready => "ADB siap",
            AdbStatus.NotFound => "ADB tidak ditemukan",
            AdbStatus.Failed => "ADB tidak merespons",
            _ => "Memeriksa ADB…"
        };

        var active = snapshot.Active;
        if (snapshot.Status != AdbStatus.Ready || active is null)
            return new WifiStatusView(snapshot.Status == AdbStatus.Ready ? "Belum ada perangkat" : "-", "-", "-", adbStatus, false);

        // Transport lain dari HP yang SAMA (ro.serialno sama), bukan HP lain.
        var samePhone = snapshot.Devices.Where(d => d.PhysicalId == active.PhysicalId).ToList();
        var usbReady = samePhone.Any(d => d.Device.Kind == DeviceKind.Usb && d.Device.State == DeviceState.Device);
        var wifi = samePhone
            .Where(d => d.Device.Kind == DeviceKind.Wireless)
            .OrderByDescending(d => d.Device.State == DeviceState.Device)
            .ThenBy(d => d.Device.Serial, StringComparer.Ordinal)
            .FirstOrDefault();
        var wifiReady = wifi is { Device.State: DeviceState.Device };

        var mode = (usbReady, wifiReady) switch
        {
            (true, true) => "USB dan Wi-Fi (USB dipakai)",
            (true, false) => "USB",
            (false, true) => "Wi-Fi",
            _ => active.Device.Kind == DeviceKind.Usb ? "USB (belum siap)" : "Wi-Fi (belum siap)"
        };

        var ip = "-";
        var port = "-";
        if (wifi is not null)
        {
            if (AdbEndpoint.TryParse(wifi.Device.Serial, out var ep)) { ip = ep.Address.ToString(); port = ep.Port.ToString(); }
            else { ip = "ditemukan otomatis (mDNS)"; }
        }

        var canDisconnect = snapshot.Devices.Any(d => d.Device.Kind == DeviceKind.Wireless && AdbEndpoint.TryParse(d.Device.Serial, out _));
        return new WifiStatusView(mode, ip, port, adbStatus, canDisconnect);
    }
}
