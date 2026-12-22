using IDCam.Streaming.H264;

namespace IDCam.Streaming.Decoding;

/// <summary>
/// Dipanggil pada thread decoder untuk setiap gambar BGRA (4 byte per piksel, baris berurutan tanpa padding).
/// Buffer hanya berlaku selama pemanggilan: penerima WAJIB menyalin bila perlu.
/// </summary>
public delegate void FrameHandler(ReadOnlySpan<byte> bgra, int width, int height);

/// <summary>Mengubah aliran H.264 Annex-B menjadi gambar BGRA. Implementasi dapat diganti (ffmpeg, Media Foundation) tanpa mengubah sesi streaming.</summary>
public interface IVideoDecoder : IAsyncDisposable
{
    /// <summary>Ukuran gambar keluaran (sudah diperkecil untuk preview).</summary>
    VideoDimensions OutputSize { get; }

    /// <summary>Selesai ketika decoder berhenti (aliran habis, proses mati, atau dibuang).</summary>
    Task Completed { get; }

    /// <summary>Pesan galat terakhir dari decoder untuk diagnosis.</summary>
    IReadOnlyList<string> RecentErrors { get; }

    ValueTask WriteAsync(ReadOnlyMemory<byte> annexB, CancellationToken cancellationToken);
}

public interface IVideoDecoderFactory
{
    /// <summary>Gagal cepat (sebelum apa pun dikirim ke ponsel) bila decoder tidak tersedia.</summary>
    /// <exception cref="StreamingException">Decoder tidak ditemukan.</exception>
    void EnsureAvailable();

    /// <exception cref="StreamingException">Decoder tidak ditemukan atau gagal dijalankan.</exception>
    IVideoDecoder Create(VideoDimensions source, int previewMaxWidth, FrameHandler onFrame);
}

public static class PreviewSizing
{
    /// <summary>Ukuran keluaran genap. Lebar dibatasi <paramref name="maxWidth"/>, proporsi dijaga.</summary>
    public static VideoDimensions Fit(VideoDimensions source, int maxWidth)
    {
        var width = source.Width;
        var height = source.Height;
        if ((maxWidth > 0 && width > maxWidth) || height > 2160)
        {
            var scale = Math.Min(maxWidth > 0 ? (double)maxWidth / width : 1, 2160.0 / height);
            width = (int)Math.Round(width * scale);
            height = (int)Math.Round(height * scale);
        }
        width = Math.Max(2, width & ~1);
        height = Math.Max(2, height & ~1);
        return new VideoDimensions(width, height);
    }
}
