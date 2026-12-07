namespace IDCam.Adb;

public enum DeviceState
{
    Unknown,
    Device,        // "device": terhubung dan terotorisasi
    Offline,
    Unauthorized,  // belum menyetujui kunci RSA di ponsel
    Authorizing,
    NoPermissions, // masalah izin USB/udev
    Connecting,
    Recovery,
    Bootloader,
    Sideload
}

/// <summary>IDCam hanya mengenal perangkat fisik. Emulator disaring di parser dan monitor, jadi tidak pernah menjadi AdbDevice.</summary>
public enum DeviceKind { Usb, Wireless }

/// <summary>Satu baris dari <c>adb devices -l</c>. Serial adalah satu-satunya identitas perangkat; model hanya label. Serial fisik bersifat sensitif: jangan ditulis ke log.</summary>
public sealed record AdbDevice(
    string Serial,
    DeviceState State,
    string? Model = null,
    string? Product = null,
    string? TransportId = null)
{
    public DeviceKind Kind =>
        Serial.Contains(':') || Serial.Contains("_adb-tls-connect", StringComparison.Ordinal) ? DeviceKind.Wireless : DeviceKind.Usb;

    /// <summary>Koneksi TCP (ip:port) atau layanan mDNS Wireless Debugging.</summary>
    public bool IsWireless => Kind == DeviceKind.Wireless;

    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? "Ponsel Android" : Model!;
}

/// <summary>Properti ponsel hasil <c>getprop</c>.</summary>
/// <param name="HardwareSerial">Nilai ro.serialno. Dipakai hanya untuk mengenali HP yang sama lewat dua transport (USB dan Wi-Fi); identitas transport tetap serial adb.</param>
public sealed record DeviceProps(string Manufacturer, string Model, string AndroidRelease, int ApiLevel, string? HardwareSerial = null);
