using IDCam.Core.Settings;
using IDCam.Streaming.H264;
using Xunit;

namespace IDCam.Streaming.Tests;

public class ServerArgumentsTests
{
    private static CameraStreamRequest Req(CameraFacing cam = CameraFacing.Back, StreamResolution res = StreamResolution.P1080, int fps = 30)
        => new("SERIAL123", cam, res, fps);

    [Fact]
    public void Mode_raw_stream_tanpa_audio_dengan_soket_kontrol_untuk_senter_dan_zoom()
    {
        var args = ScrcpyServerArguments.Build(Req(), 0x1234abcd);
        Assert.Contains("scid=1234abcd", args);
        Assert.Contains("video_source=camera", args);
        Assert.Contains("audio=false", args);
        Assert.Contains("control=true", args);
        Assert.DoesNotContain("control=false", args);
        Assert.Contains("tunnel_forward=true", args);
        Assert.Contains("raw_stream=true", args);
        Assert.Contains("cleanup=false", args);
        Assert.Contains("video_codec=h264", args);
    }

    [Fact]
    public void Byte_konfirmasi_diaktifkan_setelah_raw_stream_agar_menimpanya()
    {
        // Server memproses opsi berurutan: raw_stream=true mematikan dummy byte, jadi send_dummy_byte=true harus datang SETELAHNYA.
        var args = ScrcpyServerArguments.Build(Req(), 1).ToList();
        Assert.True(args.IndexOf("send_dummy_byte=true") > args.IndexOf("raw_stream=true"));
    }

    [Fact]
    public void Tidak_menyalakan_senter_atau_zoom_awal_lewat_argumen()
    {
        // Senter harus selalu mati saat sesi baru dan zoom mulai 1,0x: kondisi awal dijamin dengan TIDAK mengirim opsi ini.
        var args = ScrcpyServerArguments.Build(Req(), 1);
        Assert.DoesNotContain(args, a => a.StartsWith("camera_torch="));
        Assert.DoesNotContain(args, a => a.StartsWith("camera_zoom="));
    }

    [Fact]
    public void Ukuran_fps_dan_arah_kamera_mengikuti_permintaan()
    {
        var args = ScrcpyServerArguments.Build(Req(CameraFacing.Front, StreamResolution.P720, 60), 1);
        Assert.Contains("camera_facing=front", args);
        Assert.Contains("camera_ar=16:9", args);
        Assert.Contains("max_size=1280", args);
        Assert.Contains("camera_fps=60", args);
        Assert.Contains("video_bit_rate=6000000", args);
    }

    [Fact]
    public void Tidak_memakai_opsi_yang_saling_melarang()
    {
        // Pilih rasio dan batas ukuran agar scrcpy memilih ukuran tangkapan yang tersedia.
        var args = ScrcpyServerArguments.Build(Req(), 1);
        Assert.DoesNotContain(args, a => a.StartsWith("camera_id="));
        Assert.DoesNotContain(args, a => a.StartsWith("camera_size="));
        Assert.Contains("max_size=1920", args);
        Assert.Contains("camera_ar=16:9", args);
    }

    [Fact]
    public void Nilai_argumen_tidak_memuat_spasi_atau_karakter_shell()
    {
        foreach (var a in ScrcpyServerArguments.Build(Req(), int.MaxValue))
            Assert.True(a.All(c => char.IsAsciiLetterOrDigit(c) || c is '=' or '_' or ':'), a);
    }

    [Theory]
    [InlineData(PreviewAspect.Ratio1x1, "1:1", 1080)]
    [InlineData(PreviewAspect.Ratio4x3, "4:3", 1440)]
    [InlineData(PreviewAspect.Ratio16x9, "16:9", 1920)]
    [InlineData(PreviewAspect.Native, "sensor", 1920)]
    public void Rasio_diminta_langsung_dari_kamera(PreviewAspect aspect, string ratio, int maxSize)
    {
        var args = ScrcpyServerArguments.Build(Req() with { Aspect = aspect }, 1);
        Assert.Contains($"camera_ar={ratio}", args);
        Assert.Contains($"max_size={maxSize}", args);
        Assert.DoesNotContain(args, a => a.StartsWith("camera_size="));
    }

    [Fact]
    public void Full_meminta_rasio_layar_dengan_batas_ukuran_stream()
    {
        var args = ScrcpyServerArguments.Build(Req() with
        {
            Aspect = PreviewAspect.Native, DisplaySize = new VideoDimensions(2340, 1080)
        }, 1);
        Assert.Contains("camera_ar=13:6", args);
        Assert.Contains("max_size=2340", args);
    }

    [Fact]
    public void Nama_soket_cocok_dengan_format_server()
    {
        Assert.Equal("scrcpy_0000002a", ScrcpyServerArguments.SocketName(42));
        Assert.Equal("scrcpy_7fffffff", ScrcpyServerArguments.SocketName(int.MaxValue));
    }

    [Fact]
    public void Scid_selalu_non_negatif()
    {
        for (var i = 0; i < 1000; i++) Assert.True(ScrcpyServerArguments.NewScid() > 0);
    }

    [Fact]
    public void Permintaan_tidak_valid_ditolak()
    {
        var ex = Assert.Throws<StreamingException>(() => ScrcpyServerArguments.Build(Req(fps: 0), 1));
        Assert.Equal(StreamFailure.InvalidRequest, ex.Kind);
        Assert.Throws<StreamingException>(() => ScrcpyServerArguments.Build(Req(fps: 500), 1));
        Assert.Throws<StreamingException>(() => ScrcpyServerArguments.Build(Req(res: (StreamResolution)99), 1));
        Assert.Throws<StreamingException>(() => ScrcpyServerArguments.Build(Req() with { Aspect = (PreviewAspect)99 }, 1));
        Assert.Throws<StreamingException>(() => ScrcpyServerArguments.Build(Req(), -5));
    }

    [Fact]
    public void Tangga_fallback_turun_dari_resolusi_diminta()
    {
        Assert.Equal(new[] { StreamResolution.P2160, StreamResolution.P1440, StreamResolution.P1080, StreamResolution.P720 },
            ScrcpyServerArguments.FallbackLadder(StreamResolution.P2160).ToArray());
        Assert.Equal(new[] { StreamResolution.P1080, StreamResolution.P720 }, ScrcpyServerArguments.FallbackLadder(StreamResolution.P1080).ToArray());
        Assert.Equal(new[] { StreamResolution.P720 }, ScrcpyServerArguments.FallbackLadder(StreamResolution.P720).ToArray());
    }
}
