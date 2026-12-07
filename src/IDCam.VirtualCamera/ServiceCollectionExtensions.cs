using Microsoft.Extensions.DependencyInjection;

namespace IDCam.VirtualCamera;

public static class ServiceCollectionExtensions
{
    /// <summary>Membutuhkan <c>AddIdCamInfrastructure()</c> (AppPaths dan logging) terdaftar lebih dulu.</summary>
    public static IServiceCollection AddIdCamVirtualCamera(this IServiceCollection services)
    {
        services.AddSingleton<IVirtualCameraDriver, VirtualCameraDriver>();
        services.AddSingleton<IVirtualCameraService, VirtualCameraService>();
        return services;
    }
}
