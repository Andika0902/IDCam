namespace IDCam.Adb;

/// <summary>Teks tampilan perangkat. Identitas selalu serial; nama hanya label untuk manusia.</summary>
public static class DeviceLabels
{
    public static string Name(MonitoredDevice d)
        => !string.IsNullOrWhiteSpace(d.Props?.Model) ? d.Props!.Model : d.Device.DisplayName;

    public static string ConnectionLabel(DeviceKind kind) => kind == DeviceKind.Wireless ? "Wi-Fi" : "USB";
}
