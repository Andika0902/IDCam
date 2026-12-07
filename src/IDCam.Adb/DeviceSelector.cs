namespace IDCam.Adb;

/// <summary>
/// Pemilihan perangkat aktif otomatis. Fungsi murni: hasil hanya bergantung pada isi daftar dan pilihan sebelumnya,
/// tidak pada urutan keluaran adb.
/// <list type="number">
/// <item>Pilihan saat ini dipertahankan selama masih ada dan siap.</item>
/// <item>Bila tidak, pilih perangkat siap: USB lebih dulu daripada Wi-Fi, lalu serial (ordinal).</item>
/// <item>Bila tidak ada yang siap, tetap tunjukkan perangkat yang sama (agar status "menunggu izin" tidak melompat-lompat),
/// atau yang pertama secara deterministik. Perangkat tidak siap hanya untuk menampilkan status, tidak pernah untuk streaming.</item>
/// </list>
/// </summary>
public static class DeviceSelector
{
    public static string? SelectActive(IEnumerable<MonitoredDevice> devices, string? currentSerial)
    {
        var ordered = devices.OrderBy(d => d.Device.Kind).ThenBy(d => d.Device.Serial, StringComparer.Ordinal).ToList();

        var current = currentSerial is null ? null : ordered.FirstOrDefault(d => d.Device.Serial == currentSerial);
        if (current is { Readiness: StreamReadiness.Ready })
        {
            if (current.Device.Kind == DeviceKind.Wireless)
            {
                var usbOfSamePhone = ordered.FirstOrDefault(d =>
                    d.Readiness == StreamReadiness.Ready && d.Device.Kind == DeviceKind.Usb && d.PhysicalId == current.PhysicalId);
                if (usbOfSamePhone is not null) return usbOfSamePhone.Device.Serial;
            }
            return current.Device.Serial;
        }

        var ready = ordered.FirstOrDefault(d => d.Readiness == StreamReadiness.Ready);
        if (ready is not null) return ready.Device.Serial;

        return current?.Device.Serial ?? ordered.FirstOrDefault()?.Device.Serial;
    }
}
