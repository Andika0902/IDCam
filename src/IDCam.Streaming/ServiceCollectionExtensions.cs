using IDCam.Streaming.Decoding;
using IDCam.Streaming.Device;
using Microsoft.Extensions.DependencyInjection;

namespace IDCam.Streaming;

public static class ServiceCollectionExtensions
{
    /// <summary>Membutuhkan <c>AddIdCamAdb()</c> dan logging terdaftar lebih dulu (IAdbLocator, IProcessRunner, ILoggerFactory).</summary>
    public static IServiceCollection AddIdCamStreaming(this IServiceCollection services)
    {
        services.AddSingleton<IProcessHost, ProcessHost>();
        services.AddSingleton<IStreamAdb, StreamAdb>();
        services.AddSingleton<IScrcpyServerFile, ScrcpyServerFile>();
        services.AddSingleton<IFfmpegLocator, FfmpegLocator>();
        services.AddSingleton<IVideoDecoderFactory, FfmpegDecoderFactory>();
        services.AddSingleton<Control.ICameraProbe, Control.CameraProbe>();
        services.AddSingleton<ICameraStreamer, CameraStreamer>();
        return services;
    }
}
