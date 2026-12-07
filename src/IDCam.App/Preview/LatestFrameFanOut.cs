using IDCam.Streaming.Decoding;
using System.Diagnostics;

namespace IDCam.App.Preview;

/// <summary>
/// Delivers a single copied frame to independent, bounded consumers. Three reusable buffers
/// are shared by reference count; each consumer owns one replaceable pending reference.
/// </summary>
internal sealed class LatestFrameFanOut : IDisposable
{
    private sealed class FrameBuffer
    {
        public byte[] Data = Array.Empty<byte>();
        public int References;
        public int Width, Height;
    }

    private readonly object _gate = new();
    private readonly object[] _deliveryGates = { new(), new() };
    private readonly FrameHandler[] _consumers;
    private readonly FrameBuffer[] _pool = { new(), new(), new() };
    private readonly FrameBuffer?[] _pending = new FrameBuffer?[2];
    private readonly Thread[] _workers = new Thread[2];
    private bool _stopping;
    private int _generation;
    private long _submitted, _dropped, _replaced;
    private long _copyTicks, _copyCount, _copyMaxTicks;

    public LatestFrameFanOut(FrameHandler preview, FrameHandler virtualCamera)
    {
        _consumers = new[] { preview, virtualCamera };
        for (var i = 0; i < _workers.Length; i++)
        {
            var consumer = i;
            _workers[i] = new Thread(() => Run(consumer)) { IsBackground = true, Name = $"IDCam.FrameFanOut.{consumer}" };
            _workers[i].Start();
        }
    }

    public long Submitted => Interlocked.Read(ref _submitted);
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Replaced => Interlocked.Read(ref _replaced);
    public double CopyAverageMs
    {
        get
        {
            var count = Interlocked.Read(ref _copyCount);
            return count == 0 ? 0 : Interlocked.Read(ref _copyTicks) * 1000.0 / Stopwatch.Frequency / count;
        }
    }
    public double CopyMaxMs => Interlocked.Read(ref _copyMaxTicks) * 1000.0 / Stopwatch.Frequency;

    public void Submit(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)bgra.Length != (long)width * height * 4)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }

        FrameBuffer? buffer = null;
        int generation;
        lock (_gate)
        {
            if (_stopping) return;
            generation = _generation;
            foreach (var candidate in _pool)
            {
                if (candidate.References != 0) continue;
                if (candidate.Data.Length != bgra.Length) candidate.Data = new byte[bgra.Length];
                candidate.References = 1; // producer owns the slot while copying
                buffer = candidate;
                break;
            }
        }

        if (buffer is null)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }

        var copyStarted = Stopwatch.GetTimestamp();
        bgra.CopyTo(buffer.Data);
        var copyTicks = Stopwatch.GetTimestamp() - copyStarted;
        Interlocked.Add(ref _copyTicks, copyTicks);
        Interlocked.Increment(ref _copyCount);
        UpdateMax(ref _copyMaxTicks, copyTicks);
        lock (_gate)
        {
            if (_stopping || generation != _generation)
            {
                Release(buffer);
                Interlocked.Increment(ref _dropped);
                return;
            }

            buffer.Width = width;
            buffer.Height = height;
            for (var i = 0; i < _pending.Length; i++)
            {
                if (_pending[i] is { } previous)
                {
                    Interlocked.Increment(ref _replaced);
                    Release(previous);
                }
                _pending[i] = buffer;
                buffer.References++;
                Monitor.PulseAll(_gate);
            }
            Release(buffer); // producer's reference
            Interlocked.Increment(ref _submitted);
        }
    }

    /// <summary>Invalidates queued frames and waits for active consumer calls to finish.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _generation++;
            for (var i = 0; i < _pending.Length; i++)
            {
                if (_pending[i] is { } frame) Release(frame);
                _pending[i] = null;
            }
        }
        lock (_deliveryGates[0]) { }
        lock (_deliveryGates[1]) { }
    }

    private void Run(int consumer)
    {
        while (true)
        {
            FrameBuffer frame;
            int generation;
            lock (_gate)
            {
                while (!_stopping && _pending[consumer] is null) Monitor.Wait(_gate);
                if (_stopping) return;
                frame = _pending[consumer]!;
                _pending[consumer] = null;
                generation = _generation;
            }

            try
            {
                lock (_deliveryGates[consumer])
                {
                    lock (_gate)
                    {
                        if (_stopping || generation != _generation) continue;
                    }
                    _consumers[consumer](frame.Data.AsSpan(0, frame.Width * frame.Height * 4), frame.Width, frame.Height);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("IDCam fan-out consumer {0} failed: {1}", consumer, ex);
            }
            finally
            {
                lock (_gate) Release(frame);
            }
        }
    }

    private static void Release(FrameBuffer buffer)
    {
        if (--buffer.References < 0) throw new InvalidOperationException("Frame buffer reference count underflow.");
    }

    private static void UpdateMax(ref long target, long value)
    {
        var current = Interlocked.Read(ref target);
        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);
            if (observed == current) return;
            current = observed;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            _generation++;
            for (var i = 0; i < _pending.Length; i++)
            {
                if (_pending[i] is { } frame) Release(frame);
                _pending[i] = null;
            }
            Monitor.PulseAll(_gate);
        }
        foreach (var worker in _workers)
            if (Thread.CurrentThread != worker) worker.Join();
    }
}
