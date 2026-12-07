using IDCam.Adb;

namespace IDCam.App.ViewModels;

/// <summary>Status perangkat USB untuk kartu "Koneksi USB". Key adalah kunci lokalisasi (bukan teks) agar ikut berganti bahasa; Arg mengisi {0}.</summary>
public sealed record UsbStatusView(string Key, string? Arg, bool IsOk);

/// <summary>
/// Hanya membaca <see cref="DeviceSnapshot"/> yang sudah ada; tidak mengubah deteksi perangkat, pemilihan perangkat otomatis, atau prioritas USB.
/// Serial perangkat sengaja tidak pernah masuk ke teks (bersifat sensitif); hanya nama model.
/// </summary>
public static class UsbStatusPresenter
{
    public static UsbStatusView Present(DeviceSnapshot snapshot)
    {
        switch (snapshot.Status)
        {
            case AdbStatus.Unknown: return new("Conn_UsbStChecking", null, false);
            case AdbStatus.NotFound:
            case AdbStatus.Failed: return new("Conn_UsbStAdb", null, false);
        }

        // Perangkat USB yang siap didahulukan, lalu serial agar hasilnya deterministik.
        var usb = snapshot.Devices
            .Where(d => d.Device.Kind == DeviceKind.Usb)
            .OrderBy(d => d.Readiness == StreamReadiness.Ready ? 0 : 1)
            .ThenBy(d => d.Device.Serial, StringComparer.Ordinal)
            .FirstOrDefault();
        if (usb is null) return new("Conn_UsbStNone", null, false);

        return usb.Readiness switch
        {
            StreamReadiness.Ready => new("Conn_UsbStReady", DeviceLabels.Name(usb), true),
            StreamReadiness.Checking => new("Conn_UsbStChecking", null, false),
            StreamReadiness.NotAuthorized => new("Conn_UsbStAuth", null, false),
            StreamReadiness.Offline => new("Conn_UsbStOffline", null, false),
            StreamReadiness.UnsupportedAndroid => new("Conn_UsbStOld", null, false),
            _ => new("Conn_UsbStUnavail", null, false)
        };
    }
}
