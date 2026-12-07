using System.Diagnostics;

namespace IDCam.Streaming.Diagnostics;

/// <summary>
/// Ringkasan metrik jalur frame sejak <see cref="StreamMetrics"/> dibuat (atau sejak laporan sebelumnya pada <see cref="StreamMetrics.TakeReport"/>).
/// Semua durasi dalam milidetik. Ini mengukur waktu PEMROSESAN di PC, BUKAN latency kamera-ke-preview (itu butuh pengukuran di perangkat fisik).
/// </summary>
/// <param name="Window">Lamanya jendela pengukuran.</param>
/// <param name="BytesIn">Byte video yang dibaca dari soket.</param>
/// <param name="FramesDecoded">Frame yang keluar dari decoder.</param>
/// <param name="FramesProcessed">Frame yang berhasil diserahkan ke callback downstream (mis. pipeline), bukan bukti sudah tampil di monitor.</param>
/// <param name="FramesDropped">Frame yang dibuang karena frame yang lebih baru sudah tiba (pipeline atau antrean UI).</param>
/// <param name="DecodedFps">Frame ter-decode per detik pada jendela ini.</param>
/// <param name="DeliveredFps">Frame yang sampai ke preview per detik pada jendela ini.</param>
/// <param name="DecodeGapMaxMs">Jeda terpanjang antara dua frame ter-decode berurutan (indikasi macet di soket, decoder, atau ponsel).</param>
/// <param name="SocketReadMaxMs">Waktu tunggu terpanjang satu pembacaan soket.</param>
/// <param name="DecoderWriteAvgMs">Rata-rata waktu menulis ke stdin decoder. Tinggi = decoder tidak mengejar data yang masuk (backlog).</param>
/// <param name="DecoderWriteMaxMs">Waktu tulis terpanjang ke stdin decoder.</param>
/// <param name="ProcessAvgMs">Rata-rata waktu zoom/filter per frame yang diproses worker (0 bila semua lewat langsung).</param>
/// <param name="ProcessMaxMs">Waktu zoom/filter terpanjang.</param>
/// <param name="DeliverAvgMs">Rata-rata waktu penyerahan frame ke preview (salinan ke buffer UI), bukan waktu gambar tampil.</param>
/// <param name="DeliverMaxMs">Waktu penyerahan terpanjang.</param>
/// <param name="PendingFrames">Frame yang menunggu worker saat laporan dibuat (selalu 0 atau 1: slot terbaru, bukan antrean).</param>
/// <param name="SlicesFed">NAL frame (tipe 1 dan 5) yang diserahkan ke decoder pada jendela ini; 0 berarti sinyal umpan tidak tersedia.</param>
/// <param name="DecoderLagFrames">Selisih kumulatif frame yang sudah diumpankan dan yang sudah keluar dari decoder. Nilai kecil tetap (latensi decoder) wajar; nilai besar atau terus naik = decoder tertinggal.</param>
/// <param name="DecoderLagChange">Perubahan <see cref="DecoderLagFrames"/> sejak laporan sebelumnya (positif = tertinggal makin jauh).</param>
public sealed record StreamMetricsReport(
    TimeSpan Window, long BytesIn, long FramesDecoded, long FramesProcessed, long FramesDropped,
    double DecodedFps, double DeliveredFps, double DecodeGapMaxMs, double SocketReadMaxMs,
    double DecoderWriteAvgMs, double DecoderWriteMaxMs, double ProcessAvgMs, double ProcessMaxMs,
    double DeliverAvgMs, double DeliverMaxMs, int PendingFrames,
    long SlicesFed = 0, long DecoderLagFrames = 0, long DecoderLagChange = 0)
{
    /// <summary>
    /// Penilaian backlog. Dicurigai bila menulis ke decoder rata-rata lebih dari ~1/2 interval frame, frame dibuang lebih dari 5%, atau decoder tertinggal
    /// (selisih frame diumpankan dan ter-decode melebihi ~1/2 detik, atau naik cepat). Waktu tulis ke decoder SAJA tidak pernah dipakai untuk menyimpulkan
    /// "tidak ada backlog": pipe dan soket bisa menampung data tanpa membuat penulisan lambat. <see cref="BacklogState.NoIndication"/> butuh sinyal selisih frame;
    /// tanpa itu hasilnya <see cref="BacklogState.Unknown"/>. Ambang ini heuristik diagnosis, bukan bukti latency.
    /// </summary>
    public BacklogState Backlog(int targetFps)
    {
        var fps = Math.Max(1, targetFps);
        var frameMs = 1000.0 / fps;
        var dropRatio = FramesDecoded == 0 ? 0 : (double)FramesDropped / FramesDecoded;
        var lagging = SlicesFed > 0 && (DecoderLagFrames > fps / 2 || DecoderLagChange > Math.Max(2, fps / 10));
        if (DecoderWriteAvgMs > frameMs / 2 || dropRatio > 0.05 || lagging) return BacklogState.Suspected;
        return SlicesFed > 0 ? BacklogState.NoIndication : BacklogState.Unknown;
    }

    public bool BacklogSuspected(int targetFps) => Backlog(targetFps) == BacklogState.Suspected;

    public override string ToString()
        => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"decode {DecodedFps:F1} fps, callback downstream {DeliveredFps:F1} fps, dibuang {FramesDropped}, jeda decode maks {DecodeGapMaxMs:F0} ms, baca soket maks {SocketReadMaxMs:F0} ms, tulis decoder rata/maks {DecoderWriteAvgMs:F1}/{DecoderWriteMaxMs:F0} ms, zoom+filter rata/maks {ProcessAvgMs:F1}/{ProcessMaxMs:F0} ms, durasi callback rata/maks {DeliverAvgMs:F2}/{DeliverMaxMs:F1} ms, menunggu {PendingFrames}, tertinggal {DecoderLagFrames} frame ({DecoderLagChange:+0;-0;0})");
}

/// <summary>Hasil penilaian backlog. Tidak ada nilai "tidak ada backlog" yang pasti: paling jauh <see cref="NoIndication"/>.</summary>
public enum BacklogState { Unknown, NoIndication, Suspected }

/// <summary>
/// Penghitung agregat untuk satu jalur frame. Aman dipanggil dari banyak thread tanpa alokasi per frame dan tanpa timer. Semua penulis dan
/// <see cref="TakeReport"/> memakai satu kunci kecil (tanpa pemanggilan keluar di dalamnya, masa pegang puluhan nanodetik), sehingga satu laporan
/// adalah potret yang konsisten: pasangan jumlah/total tidak bisa terpisah oleh penulis lain, dan jendela tidak kehilangan atau menghitung ganda
/// kejadian. Laporan diminta pemanggil (<see cref="TakeReportIfDue"/> dicek dari jalur frame yang sudah ada; satu pembacaan timestamp, kunci hanya
/// diambil saat laporan benar-benar jatuh tempo).
/// </summary>
public sealed class StreamMetrics
{
    private static double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private readonly object _gate = new();
    private readonly long _created = Stopwatch.GetTimestamp();
    private long _windowStart;
    private long _lastReport;                // Interlocked: penentu siapa yang membuat laporan
    private long _lastDecodedTick;

    private long _bytesIn, _decoded, _processed, _dropped;
    private long _decodeGapMax, _readMax, _writeSum, _writeMax, _writeCount;
    private long _processSum, _processMax, _processCount, _deliverSum, _deliverMax, _deliverCount;
    private long _pending;
    private long _decodedTotal, _slicesFedTotal, _slicesAtLastReport, _lagAtLastReport;

    public StreamMetrics()
    {
        _windowStart = _created;
        _lastReport = _created;
    }

    // ---- penulis ----

    public void OnBytesRead(int bytes, long waitTicks)
    {
        lock (_gate)
        {
            _bytesIn += bytes;
            if (waitTicks > _readMax) _readMax = waitTicks;
        }
    }

    public void OnDecoderWrite(long ticks)
    {
        lock (_gate)
        {
            _writeSum += ticks;
            _writeCount++;
            if (ticks > _writeMax) _writeMax = ticks;
        }
    }

    public void OnFrameDecoded()
    {
        var now = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            if (_lastDecodedTick != 0 && now - _lastDecodedTick > _decodeGapMax) _decodeGapMax = now - _lastDecodedTick;
            _lastDecodedTick = now;
            _decoded++;
            _decodedTotal++;
        }
    }

    public void OnFrameProcessed(long processTicks, long deliverTicks)
    {
        lock (_gate)
        {
            _processed++;
            if (processTicks > 0)
            {
                _processSum += processTicks;
                _processCount++;
                if (processTicks > _processMax) _processMax = processTicks;
            }
            _deliverSum += deliverTicks;
            _deliverCount++;
            if (deliverTicks > _deliverMax) _deliverMax = deliverTicks;
        }
    }

    public void OnFrameDropped() { lock (_gate) _dropped++; }

    public void SetPending(int pending) { lock (_gate) _pending = pending; }

    /// <summary>Jumlah kumulatif NAL frame (tipe 1 dan 5) yang sudah diumpankan ke decoder (mis. <c>NalCounter.IdrFrames + NonIdrFrames</c>). Dipakai untuk menaksir backlog decoder.</summary>
    public void SetSlicesFed(long cumulative) { lock (_gate) _slicesFedTotal = cumulative; }

    // ---- pembaca ----

    public long FramesDecoded { get { lock (_gate) return _decoded; } }
    public long FramesProcessed { get { lock (_gate) return _processed; } }
    public long FramesDropped { get { lock (_gate) return _dropped; } }

    /// <summary>Membuat laporan untuk jendela sejak laporan terakhir lalu memulai jendela baru. Nilai maksimum ikut di-reset.</summary>
    public StreamMetricsReport TakeReport() => TakeReport(Stopwatch.GetTimestamp());

    private StreamMetricsReport TakeReport(long now)
    {
        lock (_gate)
        {
            var start = _windowStart;
            _windowStart = now;
            Volatile.Write(ref _lastReport, now);
            var window = TimeSpan.FromSeconds(Math.Max(1, now - start) / (double)Stopwatch.Frequency);
            var seconds = window.TotalSeconds;

            var lag = Math.Max(0, _slicesFedTotal - _decodedTotal);
            var report = new StreamMetricsReport(
                window, _bytesIn, _decoded, _processed, _dropped,
                _decoded / seconds, _processed / seconds,
                ToMs(_decodeGapMax), ToMs(_readMax),
                _writeCount == 0 ? 0 : ToMs(_writeSum) / _writeCount, ToMs(_writeMax),
                _processCount == 0 ? 0 : ToMs(_processSum) / _processCount, ToMs(_processMax),
                _deliverCount == 0 ? 0 : ToMs(_deliverSum) / _deliverCount, ToMs(_deliverMax),
                (int)_pending,
                _slicesFedTotal - _slicesAtLastReport, lag, lag - _lagAtLastReport);

            _slicesAtLastReport = _slicesFedTotal;
            _lagAtLastReport = lag;
            _bytesIn = _decoded = _processed = _dropped = 0;
            _decodeGapMax = _readMax = _writeSum = _writeMax = _writeCount = 0;
            _processSum = _processMax = _processCount = _deliverSum = _deliverMax = _deliverCount = 0;
            return report;
        }
    }

    /// <summary>Murah dipanggil per frame: satu pembacaan timestamp dan satu pembacaan volatil; kunci hanya diambil bila sudah lewat <paramref name="interval"/> sejak laporan terakhir.</summary>
    public bool TakeReportIfDue(TimeSpan interval, out StreamMetricsReport report)
    {
        var now = Stopwatch.GetTimestamp();
        var last = Volatile.Read(ref _lastReport);
        if (now - last < interval.TotalSeconds * Stopwatch.Frequency
            || Interlocked.CompareExchange(ref _lastReport, now, last) != last)
        {
            report = null!;
            return false;
        }
        report = TakeReport(now);
        return true;
    }
}
