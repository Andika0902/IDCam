namespace IDCam.Streaming;

/// <summary>
/// Versi server scrcpy yang dipin. Protokol scrcpy bukan API stabil (docs/scrcpy-integration.md bagian 3):
/// klien dan server HARUS satu versi. Untuk menaikkan versi: ganti tiga konstanta ini, cocokkan SHA256SUMS.txt rilis resmi,
/// lalu jalankan ulang tes integrasi pada HP nyata.
/// </summary>
public static class ScrcpyConstants
{
    public const string Version = "5.0.1";

    /// <summary>Nama berkas di folder tools\scrcpy. SHA-256 dari SHA256SUMS.txt rilis resmi Genymobile/scrcpy v5.0.1.</summary>
    public const string ServerFileName = "scrcpy-server-v5.0.1";
    public const string ServerSha256 = "764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536";

    /// <summary>Lokasi sementara di ponsel. Nama khusus IDCam agar tidak menimpa berkas scrcpy milik pengguna.</summary>
    public const string DeviceJarPath = "/data/local/tmp/idcam-scrcpy-server.jar";

    public const string ServerMainClass = "com.genymobile.scrcpy.Server";
    public const string SocketNamePrefix = "scrcpy";
}
