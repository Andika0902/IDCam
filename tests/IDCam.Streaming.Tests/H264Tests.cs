using IDCam.Streaming.H264;
using Xunit;

namespace IDCam.Streaming.Tests;

public class H264Tests
{
    // SPS asli hasil ffmpeg/libx264 (dengan start code 00 00 00 01 di depan), lalu PPS sebagai penutup SPS.
    private const string Pps = "0000000168ce3c80";
    private static byte[] Stream(string spsHex) => Convert.FromHexString(spsHex + Pps);

    [Fact]
    public void Baseline_720p()
    {
        Assert.True(SpsParser.TryFindDimensions(Stream("000000016742c01fda014016ec0440000003004000000f23c60ca8"), out var d));
        Assert.Equal(new VideoDimensions(1280, 720), d);
    }

    [Fact]
    public void Baseline_1080p_memakai_cropping_1088_menjadi_1080()
    {
        Assert.True(SpsParser.TryFindDimensions(Stream("000000016742c028da01e0089f970110000003001000000303c8f1832a"), out var d));
        Assert.Equal(new VideoDimensions(1920, 1080), d);
    }

    [Fact]
    public void Baseline_480p()
    {
        Assert.True(SpsParser.TryFindDimensions(Stream("000000016742c01eda0280f6c044000003000400000300f23c58ba80"), out var d));
        Assert.Equal(new VideoDimensions(640, 480), d);
    }

    [Fact]
    public void High_profile_1080p()
    {
        Assert.True(SpsParser.TryFindDimensions(Stream("0000000167640028acd940780227e5c044000003000400000300f03c60c658"), out var d));
        Assert.Equal(new VideoDimensions(1920, 1080), d);
    }

    [Fact]
    public void Sps_belum_lengkap_tidak_dianggap_ditemukan()
    {
        // Tanpa start code sesudahnya, SPS bisa saja masih terpotong.
        var bytes = Convert.FromHexString("000000016742c01fda014016ec0440000003004000000f23c60ca8");
        Assert.False(SpsParser.TryFindDimensions(bytes, out _));
    }

    [Fact]
    public void Data_acak_tidak_melempar_exception()
    {
        var rng = new Random(1234);
        for (var i = 0; i < 200; i++)
        {
            var junk = new byte[rng.Next(0, 300)];
            rng.NextBytes(junk);
            _ = SpsParser.TryFindDimensions(junk, out _);
        }
    }

    [Fact]
    public void SPS_ditemukan_walau_didahului_data_lain()
    {
        var prefix = new byte[] { 1, 2, 3, 0, 0, 1, 0x09, 0xF0 };   // AUD
        var bytes = prefix.Concat(Stream("000000016742c01fda014016ec0440000003004000000f23c60ca8")).ToArray();
        Assert.True(SpsParser.TryFindDimensions(bytes, out var d));
        Assert.Equal(1280, d.Width);
    }

    [Fact]
    public void NalCounter_hasil_sama_walau_dipotong_di_mana_saja()
    {
        // SPS, PPS, IDR, dua non-IDR, tiap NAL berisi byte non-nol dan emulation prevention.
        var stream = Convert.FromHexString(
            "000000016742c01f" + "0000000168ce3c80" + "0000000165aabb" + "00000141cc00000300dd" + "00000141ee");

        var whole = new NalCounter();
        whole.Feed(stream);
        Assert.Equal(5, whole.TotalNalUnits);
        Assert.Equal(1, whole.IdrFrames);
        Assert.Equal(2, whole.NonIdrFrames);
        Assert.Equal(2, whole.ParameterSets);

        for (var split = 1; split < stream.Length; split++)
        {
            var parts = new NalCounter();
            parts.Feed(stream.AsSpan(0, split));
            parts.Feed(stream.AsSpan(split));
            Assert.Equal(5, parts.TotalNalUnits);
            Assert.Equal(1, parts.IdrFrames);
        }
    }

    [Fact]
    public void PreviewSizing_membatasi_lebar_dan_menjaga_proporsi()
    {
        Assert.Equal(new VideoDimensions(1280, 720), Decoding.PreviewSizing.Fit(new VideoDimensions(1920, 1080), 1280));
        Assert.Equal(new VideoDimensions(1280, 720), Decoding.PreviewSizing.Fit(new VideoDimensions(3840, 2160), 1280));
        Assert.Equal(new VideoDimensions(1280, 720), Decoding.PreviewSizing.Fit(new VideoDimensions(1280, 720), 1280));
        Assert.Equal(new VideoDimensions(640, 480), Decoding.PreviewSizing.Fit(new VideoDimensions(640, 480), 1280));
        Assert.Equal(new VideoDimensions(2880, 2160), Decoding.PreviewSizing.Fit(new VideoDimensions(3840, 2880), 3840));
        var odd = Decoding.PreviewSizing.Fit(new VideoDimensions(1000, 563), 501);
        Assert.Equal(0, odd.Width % 2);
        Assert.Equal(0, odd.Height % 2);
    }
}
