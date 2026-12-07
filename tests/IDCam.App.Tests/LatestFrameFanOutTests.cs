using IDCam.App.Preview;
using Xunit;

namespace IDCam.App.Tests;

public sealed class LatestFrameFanOutTests
{
    [Fact]
    public void Consumers_berjalan_independen_dan_konsumen_lambat_hanya_menyimpan_frame_terbaru()
    {
        using var slowEntered = new ManualResetEventSlim();
        using var releaseSlow = new ManualResetEventSlim();
        using var fastLatest = new ManualResetEventSlim();
        var slowFrames = new List<byte>();
        using var fanOut = new LatestFrameFanOut(
            (_, _, _) => { slowEntered.Set(); releaseSlow.Wait(); lock (slowFrames) slowFrames.Add(1); },
            (frame, _, _) => { if (frame[0] == 10) fastLatest.Set(); });

        var frame = new byte[4];
        frame[0] = 1;
        fanOut.Submit(frame, 1, 1);
        Assert.True(slowEntered.Wait(TimeSpan.FromSeconds(2)));

        for (byte i = 2; i <= 10; i++)
        {
            frame[0] = i;
            fanOut.Submit(frame, 1, 1);
        }

        Assert.True(fastLatest.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(10, fanOut.Submitted);
        releaseSlow.Set();
    }

    [Fact]
    public async Task Reset_membuang_frame_pending_dan_mencegah_pengiriman_sesi_lama()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var seen = new List<byte>();
        using var fanOut = new LatestFrameFanOut(
            (frame, _, _) => { entered.Set(); release.Wait(); lock (seen) seen.Add(frame[0]); },
            (_, _, _) => { });

        var frame = new byte[4];
        frame[0] = 1;
        fanOut.Submit(frame, 1, 1);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        frame[0] = 2;
        fanOut.Submit(frame, 1, 1);

        var allowCallbackToFinish = Task.Run(async () =>
        {
            await Task.Delay(100);
            release.Set();
        });
        fanOut.Reset();
        await allowCallbackToFinish;
        lock (seen) Assert.Single(seen);
    }
}
