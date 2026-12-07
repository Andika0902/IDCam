using System.Diagnostics;
using IDCam.Streaming.Diagnostics;
using Xunit;

namespace IDCam.Streaming.Tests;

public class StreamMetricsTests
{
    private static StreamMetricsReport Report(double writeAvgMs = 0, long fed = 0, long lag = 0, long lagChange = 0, long decoded = 100, long dropped = 0)
        => new(TimeSpan.FromSeconds(5), 0, decoded, decoded, dropped, 30, 30, 0, 0, writeAvgMs, writeAvgMs, 0, 0, 0, 0, 0, fed, lag, lagChange);

    // Cacat lama: tiap kolom di-Exchange sendiri-sendiri, sehingga jumlah dan total bisa terpisah oleh penulis lain (rata-rata palsu).
    [Fact]
    public async Task TakeReport_konsisten_di_bawah_banyak_penulis_rata_rata_selalu_tepat_dan_tidak_ada_kejadian_hilang()
    {
        const int writers = 4, perWriter = 50_000;
        const long ticks = 1000;
        var metrics = new StreamMetrics();
        using var start = new Barrier(writers + 1);
        var finished = 0;
        var tasks = Enumerable.Range(0, writers).Select(_ => Task.Run(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < perWriter; i++) { metrics.OnDecoderWrite(ticks); metrics.OnFrameDecoded(); }
            Interlocked.Increment(ref finished);
        })).ToArray();

        var reports = new List<StreamMetricsReport>();
        start.SignalAndWait();
        while (Volatile.Read(ref finished) < writers) reports.Add(metrics.TakeReport());
        await Task.WhenAll(tasks);
        reports.Add(metrics.TakeReport());

        var expectedAvg = ticks * 1000.0 / Stopwatch.Frequency;
        foreach (var r in reports.Where(r => r.DecoderWriteAvgMs != 0))
            Assert.InRange(r.DecoderWriteAvgMs, expectedAvg * (1 - 1e-9), expectedAvg * (1 + 1e-9));
        Assert.Equal(writers * perWriter, reports.Sum(r => r.FramesDecoded));
    }

    [Fact]
    public async Task TakeReportIfDue_dari_banyak_thread_menghitung_setiap_kejadian_tepat_sekali()
    {
        const int writers = 4, perWriter = 20_000;
        var metrics = new StreamMetrics();
        var reports = new List<StreamMetricsReport>();
        using var start = new Barrier(writers);
        var tasks = Enumerable.Range(0, writers).Select(_ => Task.Run(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < perWriter; i++)
            {
                metrics.OnFrameDecoded();
                if (metrics.TakeReportIfDue(TimeSpan.Zero, out var r)) lock (reports) reports.Add(r);
            }
        })).ToArray();
        await Task.WhenAll(tasks);
        reports.Add(metrics.TakeReport());
        Assert.Equal(writers * perWriter, reports.Sum(r => r.FramesDecoded));
    }

    [Fact]
    public void TakeReportIfDue_tidak_membuat_laporan_sebelum_interval_dan_tidak_menyentuh_penghitung()
    {
        var metrics = new StreamMetrics();
        metrics.OnFrameDecoded();
        Assert.False(metrics.TakeReportIfDue(TimeSpan.FromHours(1), out _));
        Assert.Equal(1, metrics.FramesDecoded);
        Assert.True(metrics.TakeReportIfDue(TimeSpan.Zero, out var report));
        Assert.Equal(1, report.FramesDecoded);
    }

    [Fact]
    public void Callback_pipeline_dilaporkan_terpisah_dari_decode()
    {
        var metrics = new StreamMetrics();
        metrics.OnFrameDecoded();
        metrics.OnFrameProcessed(0, Stopwatch.Frequency / 1000); // callback 1 ms

        var report = metrics.TakeReport();

        Assert.Equal(1, report.FramesDecoded);
        Assert.Equal(1, report.FramesProcessed);
        Assert.True(report.DeliveredFps > 0);
        Assert.InRange(report.DeliverAvgMs, 0.99, 1.01);
    }

    // Waktu tulis decoder yang rendah SAJA tidak boleh disimpulkan sebagai "tidak ada backlog".
    [Fact]
    public void Waktu_tulis_rendah_tanpa_sinyal_selisih_frame_adalah_Unknown_bukan_NoIndication()
    {
        Assert.Equal(BacklogState.Unknown, Report(writeAvgMs: 0.1, fed: 0).Backlog(30));
        Assert.False(Report(writeAvgMs: 0.1, fed: 0).BacklogSuspected(30));
    }

    [Fact]
    public void Decoder_tertinggal_terdeteksi_walau_waktu_tulis_rendah()
    {
        Assert.Equal(BacklogState.Suspected, Report(writeAvgMs: 0.1, fed: 150, lag: 40, lagChange: 0).Backlog(30));   // > 1/2 detik tertinggal
        Assert.Equal(BacklogState.Suspected, Report(writeAvgMs: 0.1, fed: 150, lag: 6, lagChange: 10).Backlog(30));   // naik cepat
        Assert.Equal(BacklogState.NoIndication, Report(writeAvgMs: 0.1, fed: 150, lag: 2, lagChange: 0).Backlog(30));
    }

    [Fact]
    public void Waktu_tulis_tinggi_dan_frame_dibuang_tetap_dicurigai()
    {
        Assert.Equal(BacklogState.Suspected, Report(writeAvgMs: 20, fed: 150, lag: 1).Backlog(30));
        Assert.Equal(BacklogState.Suspected, Report(writeAvgMs: 0.1, fed: 150, lag: 1, decoded: 100, dropped: 10).Backlog(30));
    }

    [Fact]
    public void Selisih_frame_dihitung_dari_umpan_dikurangi_ter_decode_dan_perubahannya_per_laporan()
    {
        var metrics = new StreamMetrics();
        metrics.SetSlicesFed(100);
        for (var i = 0; i < 20; i++) metrics.OnFrameDecoded();
        var first = metrics.TakeReport();
        Assert.Equal(100, first.SlicesFed);
        Assert.Equal(80, first.DecoderLagFrames);
        Assert.Equal(80, first.DecoderLagChange);
        Assert.Equal(BacklogState.Suspected, first.Backlog(30));

        metrics.SetSlicesFed(130);
        for (var i = 0; i < 30; i++) metrics.OnFrameDecoded();
        var second = metrics.TakeReport();
        Assert.Equal(30, second.SlicesFed);
        Assert.Equal(80, second.DecoderLagFrames);
        Assert.Equal(0, second.DecoderLagChange);
    }
}
