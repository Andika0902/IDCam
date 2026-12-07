// LOGIKA LAMA PreviewSurface (dari IDCam-updated.zip) dibungkus dengan antarmuka PreviewCore yang sama agar tes regresi bisa dikompilasi.
// Timpa src/IDCam.App/Preview/PreviewCore.cs dengan berkas ini untuk melihat tes PreviewCoreTests GAGAL pada logika lama
// (tanpa generasi, tanpa flag _hasPending, Clear dijadwalkan sebagai tindakan terpisah).
namespace IDCam.App.Preview;

internal sealed class PreviewCore
{
    private readonly object _gate = new();
    private readonly Action<Action> _post;
    private readonly Action<byte[], int, int> _draw;
    private readonly Action _clear;
    private byte[] _pending = Array.Empty<byte>();
    private byte[] _render = Array.Empty<byte>();
    private int _width, _height;
    private bool _scheduled;
    private long _skipped, _drawn;

    public PreviewCore(Action<Action> post, Action<byte[], int, int> draw, Action clear) { _post = post; _draw = draw; _clear = clear; }

    public long Skipped => Interlocked.Read(ref _skipped);
    public long Drawn => Interlocked.Read(ref _drawn);

    public void OnFrame(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length != width * height * 4) return;
        lock (_gate)
        {
            if (_pending.Length != bgra.Length) _pending = new byte[bgra.Length];
            bgra.CopyTo(_pending);
            _width = width;
            _height = height;
            if (_scheduled) { Interlocked.Increment(ref _skipped); return; }
            _scheduled = true;
        }
        _post(Flush);
    }

    public void Clear()
    {
        lock (_gate) { _scheduled = false; _width = 0; _height = 0; }
        _post(_clear);
    }

    private void Flush()
    {
        int width, height;
        byte[] buffer;
        lock (_gate)
        {
            _scheduled = false;
            if (_width == 0 || _height == 0) return;
            (_pending, _render) = (_render, _pending);
            width = _width; height = _height; buffer = _render;
        }
        _draw(buffer, width, height);
        Interlocked.Increment(ref _drawn);
    }
}
