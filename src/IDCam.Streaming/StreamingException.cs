namespace IDCam.Streaming;

public enum StreamFailure
{
    ServerFileMissing,
    ServerFileCorrupt,
    DecoderNotFound,
    AdbUnavailable,
    InvalidRequest,
    ServerExited,       // server di ponsel berhenti sebelum mengirim video (mis. izin kamera ditolak, kamera dipakai aplikasi lain)
    NoVideo,            // tersambung tetapi tidak ada byte video sampai batas waktu
    NoFrames,           // byte video diterima tetapi decoder tidak menghasilkan gambar
    ConnectionLost,     // stream berhenti di tengah jalan (kabel dicabut, jaringan putus)
    ControlUnavailable, // perintah kamera (senter/zoom) diminta saat sesi belum siap
    Unsupported,        // kamera yang dipakai tidak mendukung fitur yang diminta
    ControlFailed,      // perintah dikirim tetapi ponsel tidak mengonfirmasi atau menolaknya
    Internal
}

/// <summary>Pesan (Message) selalu berbahasa Indonesia dan aman ditampilkan langsung ke pengguna.</summary>
public sealed class StreamingException : Exception
{
    public StreamingException(StreamFailure kind, string message, Exception? inner = null) : base(message, inner) => Kind = kind;

    public StreamFailure Kind { get; }
}
