using IDCam.Adb.Process;
using Microsoft.Extensions.DependencyInjection;

namespace IDCam.Adb;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIdCamAdb(this IServiceCollection services)
    {
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IAdbLocator, AdbLocator>();
        services.AddSingleton<IAdbClient, AdbClient>();
        services.AddSingleton<IDeviceMonitor, DeviceMonitor>();
        services.AddSingleton<IWifiConnectionService, WifiConnectionService>();
        services.AddSingleton<IDeviceConnectionService, DeviceConnectionService>();
        return services;
    }
}
