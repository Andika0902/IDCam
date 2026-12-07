namespace IDCam.Adb;

/// <summary>Batas versi Android. Angka ini berasal dari dokumentasi yang saya ingat dan WAJIB diverifikasi terhadap versi scrcpy yang dipin.</summary>
public static class AndroidRequirements
{
    /// <summary>Wireless Debugging dan pairing code: Android 11 (API 30).</summary>
    public const int MinApiWirelessDebugging = 30;

    /// <summary>Sumber kamera scrcpy (--video-source=camera): Android 12 (API 31). Needs verification.</summary>
    public const int MinApiCameraSource = 31;
}

public enum StreamReadiness
{
    Checking,           // props belum terbaca
    NotAuthorized,      // menunggu persetujuan di ponsel
    Offline,
    UnsupportedAndroid, // terhubung, tetapi Android terlalu lama untuk sumber kamera
    Ready,              // prasyarat terpenuhi; BUKAN bukti streaming sudah berhasil
    Unavailable         // recovery/bootloader/izin USB bermasalah/props gagal dibaca
}

public static class DeviceReadiness
{
    public static StreamReadiness Evaluate(AdbDevice device, DeviceProps? props, bool propsFailed = false)
    {
        switch (device.State)
        {
            case DeviceState.Unauthorized:
            case DeviceState.Authorizing:
                return StreamReadiness.NotAuthorized;
            case DeviceState.Offline:
            case DeviceState.Connecting:
                return StreamReadiness.Offline;
            case DeviceState.Device:
                if (props is null) return propsFailed ? StreamReadiness.Unavailable : StreamReadiness.Checking;
                return props.ApiLevel < AndroidRequirements.MinApiCameraSource
                    ? StreamReadiness.UnsupportedAndroid
                    : StreamReadiness.Ready;
            default:
                return StreamReadiness.Unavailable;
        }
    }
}
