using System.Globalization;
using IDCam.Core.Settings;
using IDCam.Streaming.Device;

namespace IDCam.Streaming;

/// <summary>
/// Membangun argumen server scrcpy untuk mode "standalone": video kamera saja, H.264 mentah (raw_stream) lewat soket video,
/// ditambah satu soket kontrol (senter dan zoom kamera), tanpa audio dan tanpa metadata. Nama dan arti opsi diverifikasi terhadap Options.java v5.0.1.
/// </summary>
public static class ScrcpyServerArguments
{
    public static int NewScid() => Random.Shared.Next(1, int.MaxValue); // 31-bit non-negatif

    public static string SocketName(int scid) => string.Create(CultureInfo.InvariantCulture, $"{ScrcpyConstants.SocketNamePrefix}_{scid:x8}");

    /// <summary>Bitrate H.264 menurut resolusi. Angka konservatif untuk USB dan Wi-Fi; belum diukur pada perangkat nyata.</summary>
    public static int BitRateFor(StreamResolution resolution) => resolution switch
    {
        StreamResolution.P720 => 6_000_000,
        StreamResolution.P1080 => 10_000_000,
        StreamResolution.P1440 => 16_000_000,
        StreamResolution.P2160 => 25_000_000,
        _ => 8_000_000
    };

    /// <summary>Daftar nilai "kunci=nilai" setelah nomor versi.</summary>
    public static IReadOnlyList<string> Build(CameraStreamRequest request, int scid)
    {
        if (!Enum.IsDefined(request.Camera)) throw new StreamingException(StreamFailure.InvalidRequest, "Pilihan kamera tidak valid.");
        if (!Enum.IsDefined(request.Resolution)) throw new StreamingException(StreamFailure.InvalidRequest, "Pilihan resolusi tidak valid.");
        if (!Enum.IsDefined(request.Aspect)) throw new StreamingException(StreamFailure.InvalidRequest, "Pilihan rasio kamera tidak valid.");
        if (request.FrameRate is < 1 or > 120) throw new StreamingException(StreamFailure.InvalidRequest, "Frame rate tidak valid.");
        if (scid < 0) throw new StreamingException(StreamFailure.InvalidRequest, "scid tidak valid.");

        var (width, height) = request.Resolution.ToSize();
        var (aspect, maxSize) = request.Aspect switch
        {
            PreviewAspect.Ratio1x1 => ("1:1", height),
            PreviewAspect.Ratio4x3 => ("4:3", height * 4 / 3),
            PreviewAspect.Ratio16x9 => ("16:9", width),
            PreviewAspect.Native when request.DisplaySize is { Width: > 0, Height: > 0 } display =>
                (AndroidDisplaySize.Ratio(display), PreviewAspectExtensions.FullSize(height, (double)display.Width / display.Height).Width),
            _ => ("sensor", width)
        };
        var facing = request.Camera == CameraFacing.Front ? "front" : "back";
        var inv = CultureInfo.InvariantCulture;

        return new[]
        {
            string.Create(inv, $"scid={scid:x8}"),
            "log_level=info",
            "video=true",
            "audio=false",
            "control=true",       // control channel pada sesi yang sama: hanya dipakai untuk senter dan zoom kamera, tidak ada input ke layar
            "video_source=camera",
            $"camera_facing={facing}",
            $"camera_ar={aspect}",
            string.Create(inv, $"max_size={maxSize}"),
            string.Create(inv, $"camera_fps={request.FrameRate}"),
            "video_codec=h264",
            string.Create(inv, $"video_bit_rate={BitRateFor(request.Resolution)}"),
            "tunnel_forward=true",
            "raw_stream=true",     // mematikan device meta, frame meta, stream meta, dan dummy byte: yang mengalir hanya H.264 Annex-B
            "send_dummy_byte=true", // setelah raw_stream (opsi berikutnya menimpa): 1 byte konfirmasi agar soket kontrol baru disambung setelah soket video benar-benar diterima server
            "cleanup=false"        // tanpa control channel; berkas di ponsel dihapus sendiri oleh IDCam saat berhenti
        };
    }

    /// <summary>Resolusi yang dicoba berurutan: yang diminta, lalu yang lebih rendah. Ukuran kamera yang dilaporkan HP bersifat deklaratif, bukan jaminan.</summary>
    public static IReadOnlyList<StreamResolution> FallbackLadder(StreamResolution requested)
        => Enum.GetValues<StreamResolution>().Where(r => r <= requested).OrderByDescending(r => r).ToArray();
}
