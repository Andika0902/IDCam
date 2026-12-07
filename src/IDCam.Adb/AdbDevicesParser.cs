namespace IDCam.Adb;

public static class AdbDevicesParser
{
    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "product", "model", "device", "transport_id", "usb"
    };

    /// <summary>Mengurai keluaran <c>adb devices -l</c>. Baris tidak dikenal diabaikan, bukan dilempar.</summary>
    public static IReadOnlyList<AdbDevice> Parse(string? output)
    {
        var result = new List<AdbDevice>();
        if (string.IsNullOrWhiteSpace(output)) return result;
        var indexBySerial = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("* ", StringComparison.Ordinal)) continue;                       // pesan daemon
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase)) continue;      // versi tidak cocok
            if (line.StartsWith("error", StringComparison.OrdinalIgnoreCase)) continue;

            var firstSpace = IndexOfWhitespace(line);
            if (firstSpace <= 0) continue;

            var serial = line[..firstSpace];
            if (IsEmulatorSerial(serial)) continue;   // IDCam hanya untuk perangkat fisik; emulator tidak pernah masuk model
            var rest = line[firstSpace..].Trim();
            if (rest.Length == 0) continue;

            DeviceState state;
            string remainder;
            if (rest.StartsWith("no permissions", StringComparison.OrdinalIgnoreCase))
            {
                state = DeviceState.NoPermissions;
                remainder = string.Empty; // sisa teks berisi saran udev, bukan pasangan key:value
            }
            else
            {
                var stateEnd = IndexOfWhitespace(rest);
                var token = stateEnd < 0 ? rest : rest[..stateEnd];
                state = MapState(token);
                remainder = stateEnd < 0 ? string.Empty : rest[stateEnd..];
            }

            string? model = null, product = null, transport = null;
            foreach (var part in remainder.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = part.IndexOf(':');
                if (colon <= 0 || colon == part.Length - 1) continue;
                var key = part[..colon];
                if (!KnownKeys.Contains(key)) continue;
                var value = part[(colon + 1)..];
                switch (key)
                {
                    case "model": model = value.Replace('_', ' '); break;
                    case "product": product = value; break;
                    case "transport_id": transport = value; break;
                }
            }

            var parsed = new AdbDevice(serial, state, model, product, transport);

            // Satu serial hanya boleh punya satu entri. Bila muncul ganda, yang berstatus "device" menang.
            if (indexBySerial.TryGetValue(serial, out var existing))
            {
                if (parsed.State == DeviceState.Device && result[existing].State != DeviceState.Device)
                    result[existing] = parsed;
                continue;
            }
            indexBySerial[serial] = result.Count;
            result.Add(parsed);
        }
        return result;
    }

    /// <summary>
    /// Serial emulator/instans virtual: "emulator-NNNN" (Android Studio), atau alamat loopback
    /// (127.x.x.x, ::1, localhost) yang dipakai BlueStacks, WSA, dsb. Perangkat fisik lewat Wi-Fi tidak pernah loopback.
    /// </summary>
    public static bool IsEmulatorSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return false;
        if (serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)) return true;

        var host = serial;
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']');
            host = close > 0 ? host[1..close] : host;
        }
        else
        {
            var colon = host.LastIndexOf(':');
            if (colon > 0 && host.IndexOf(':') == colon) host = host[..colon];
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip);
    }

    private static int IndexOfWhitespace(string s)
    {
        for (var i = 0; i < s.Length; i++)
            if (char.IsWhiteSpace(s[i])) return i;
        return -1;
    }

    private static DeviceState MapState(string token) => token.ToLowerInvariant() switch
    {
        "device" => DeviceState.Device,
        "offline" => DeviceState.Offline,
        "unauthorized" => DeviceState.Unauthorized,
        "authorizing" => DeviceState.Authorizing,
        "connecting" => DeviceState.Connecting,
        "recovery" => DeviceState.Recovery,
        "bootloader" => DeviceState.Bootloader,
        "sideload" => DeviceState.Sideload,
        _ => DeviceState.Unknown
    };
}
