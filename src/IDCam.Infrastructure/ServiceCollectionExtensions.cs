using IDCam.Core.Settings;
using IDCam.Infrastructure.Logging;
using IDCam.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;

namespace IDCam.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIdCamInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        paths.EnsureCreated();

        var levelSwitch = LoggingSetup.CreateLevelSwitch(LogVerbosity.Information);
        var serilog = LoggingSetup.CreateLogger(paths, levelSwitch);

        services.AddSingleton(paths);
        services.AddSingleton(levelSwitch);
        services.AddSingleton(serilog);
        services.AddLogging(builder => builder.ClearProviders().AddSerilog(serilog, dispose: false));
        services.AddSingleton<ISettingsService, JsonSettingsService>();
        return services;
    }
}
