namespace IDCam.Adb;

public interface IAdbClient
{
    Task<string> GetVersionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken cancellationToken = default);
    Task<DeviceProps> GetPropsAsync(string serial, CancellationToken cancellationToken = default);

    /// <summary>Pairing Wireless Debugging. Kode dikirim lewat stdin dan tidak pernah ditulis ke log.</summary>
    Task PairAsync(AdbEndpoint endpoint, string pairingCode, CancellationToken cancellationToken = default);
    Task ConnectAsync(AdbEndpoint endpoint, CancellationToken cancellationToken = default);
    Task DisconnectAsync(AdbEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>Layanan mDNS "_adb-tls-connect" yang terlihat oleh adb (port koneksi Debugging nirkabel).</summary>
    Task<IReadOnlyList<AdbEndpoint>> DiscoverConnectEndpointsAsync(CancellationToken cancellationToken = default);
}
