using IDCam.Streaming.Control;
using Xunit;

namespace IDCam.Streaming.Tests;

public class CameraParsersTests
{
    [Fact]
    public void Pesan_kontrol_cocok_dengan_protokol_scrcpy_v5_0_1()
    {
        Assert.Equal(new byte[] { 18, 1 }, CameraControlMessages.SetTorch(true));
        Assert.Equal(new byte[] { 18, 0 }, CameraControlMessages.SetTorch(false));
        Assert.Equal(new byte[] { 19, 19, 19 }, CameraControlMessages.Zoom(true, 3));
        Assert.Equal(new byte[] { 20, 20 }, CameraControlMessages.Zoom(false, 2));
        Assert.Empty(CameraControlMessages.Zoom(true, 0));
    }

    [Theory]
    [InlineData("[server] INFO: Set camera zoom: 1.0625", 1.0625)]
    [InlineData("Set camera zoom: 1.1289062", 1.1289062)]
    [InlineData("[server] INFO: Set camera zoom: 10.0", 10.0)]
    public void Log_zoom_dibaca_sebagai_nilai_aktual(string line, double expected)
    {
        Assert.True(ServerLogParser.TryParseZoom(line, out var zoom));
        Assert.Equal(expected, zoom, 6);
    }

    [Theory]
    [InlineData("Set camera zoom: abc")]
    [InlineData("Set camera zoom: -1")]
    [InlineData("Set camera zoom: 0")]
    [InlineData("Turn camera torch on")]
    [InlineData("")]
    public void Log_zoom_yang_tidak_valid_ditolak(string line) => Assert.False(ServerLogParser.TryParseZoom(line, out _));

    [Theory]
    [InlineData("[server] INFO: Turn camera torch on", true)]
    [InlineData("[server] INFO: Turn camera torch off", false)]
    public void Log_senter_dibaca(string line, bool expected)
    {
        Assert.True(ServerLogParser.TryParseTorch(line, out var on));
        Assert.Equal(expected, on);
    }

    [Fact]
    public void Log_lain_bukan_senter_dan_kesalahan_kamera_dikenali()
    {
        Assert.False(ServerLogParser.TryParseTorch("Using camera '0'", out _));
        Assert.True(ServerLogParser.IsCameraError("[server] ERROR: Camera error"));
        Assert.False(ServerLogParser.IsCameraError("Camera opened successfully"));
    }

    private const string CameraList = """
        [server] INFO: Device: [Xiaomi] Xiaomi 22071212AG (Android 15)
        [server] INFO: List of cameras:
            --camera-id=0    (back, 4000x3000, fps={15, 24, 30, 60}, zoom-range=[0.6, 10])
            --camera-id=1    (front, 3264x2448, fps={15, 30}, zoom-range=[1, 4])
            --camera-id=2    (back, 4000x3000, fps={30})
        """;

    [Fact]
    public void Daftar_kamera_dibaca_beserta_arah_dan_zoom_maksimum()
    {
        var cameras = CameraListParser.Parse(CameraList);
        Assert.Equal(3, cameras.Count);
        Assert.Equal(new CameraInfo("0", "back", 10.0), cameras[0]);
        Assert.Equal(new CameraInfo("1", "front", 4.0), cameras[1]);
        Assert.Equal(new CameraInfo("2", "back", null), cameras[2]);   // tanpa zoom-range = tanpa zoom bawaan
    }

    [Fact]
    public void Zoom_dengan_koma_desimal_dari_locale_ponsel_dibaca_benar()
    {
        var cameras = CameraListParser.Parse("    --camera-id=0    (back, 4000x3000, fps={30}, zoom-range=[0,6, 7,5])");
        Assert.Equal(7.5, cameras.Single().ZoomMax);
    }

    [Fact]
    public void Keluaran_tanpa_kamera_menghasilkan_daftar_kosong()
    {
        Assert.Empty(CameraListParser.Parse("[server] INFO: List of cameras:\n    (none)"));
        Assert.Empty(CameraListParser.Parse(""));
    }

    // CATATAN: contoh dumpsys di bawah dibuat dari ingatan format AOSP, BUKAN salinan dari Xiaomi 12T. Format asli belum diverifikasi di perangkat.
    private const string Dumpsys = """
        == Camera HAL device device@1.1/internal/0 (v3.5) static information: ==
          Resource cost: 100
          API1 info:
            Has a flash unit: true
            Facing: BACK
        == Camera HAL device device@1.1/internal/1 (v3.5) static information: ==
          API1 info:
            Has a flash unit: false
            Facing: FRONT
        == Camera HAL device device@1.1/internal/2 (v3.5) static information: ==
          API2 camera characteristics:
              android.flash.info.available (f0006): byte[1]
                [TRUE ]
        == Camera HAL device device@1.1/internal/3 (v3.5) static information: ==
              android.flash.info.available (f0006): byte[1]
                [FALSE]
        """;

    [Fact]
    public void Info_flash_per_kamera_dibaca_dari_dumpsys()
    {
        var flash = CameraFlashParser.Parse(Dumpsys);
        Assert.True(flash["0"]);
        Assert.False(flash["1"]);
        Assert.True(flash["2"]);
        Assert.False(flash["3"]);
    }

    [Fact]
    public void Dumpsys_yang_tidak_dikenali_menghasilkan_kosong_bukan_tebakan()
    {
        Assert.Empty(CameraFlashParser.Parse("Camera service tidak tersedia\nbaris acak"));
        Assert.Empty(CameraFlashParser.Parse(""));
    }

    [Fact]
    public void Fitur_flash_perangkat_dibaca_persis()
    {
        Assert.True(CameraFlashParser.HasFlashFeature("feature:android.hardware.camera\nfeature:android.hardware.camera.flash\n"));
        Assert.False(CameraFlashParser.HasFlashFeature("feature:android.hardware.camera\nfeature:android.hardware.camera.front\n"));
        Assert.False(CameraFlashParser.HasFlashFeature("feature:android.hardware.camera.flash-ready"));
    }
}
