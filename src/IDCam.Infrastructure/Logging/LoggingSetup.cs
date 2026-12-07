using IDCam.Core.Settings;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace IDCam.Infrastructure.Logging;

public static class LoggingSetup
{
    public static LoggingLevelSwitch CreateLevelSwitch(LogVerbosity verbosity)
        => new(ToSerilog(verbosity));

    public static void ApplyVerbosity(LoggingLevelSwitch levelSwitch, LogVerbosity verbosity)
        => levelSwitch.MinimumLevel = ToSerilog(verbosity);

    /// <summary>Log berputar harian, disimpan 7 hari, maksimal 5 MB per file. Tidak mencatat serial/IP perangkat.</summary>
    public static Serilog.ILogger CreateLogger(AppPaths paths, LoggingLevelSwitch levelSwitch)
        => new LoggerConfiguration()
            .MinimumLevel.ControlledBy(levelSwitch)
            .Enrich.WithProperty("App", "IDCam")
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "idcam-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 5 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

    private static LogEventLevel ToSerilog(LogVerbosity v) => v switch
    {
        LogVerbosity.Warning => LogEventLevel.Warning,
        LogVerbosity.Debug => LogEventLevel.Debug,
        _ => LogEventLevel.Information
    };
}
