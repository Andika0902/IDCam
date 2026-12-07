using IDCam.Core.Settings;
using IDCam.Streaming.Control;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.Streaming.Tests;

public class CameraProbeTests
{
    private const string List = "    --camera-id=0    (back, 4000x3000, fps={30}, zoom-range=[0.6, 10])\n    --camera-id=1    (front, 3264x2448, fps={30}, zoom-range=[1, 4])\n";

    private static (CameraProbe Probe, FakeStreamAdb Adb, FakeDevice Device) Create(string list = List, string dumpsys = "", string features = "")
    {
        var device = new FakeDevice();
        var adb = new FakeStreamAdb(device) { CameraListOutput = list, DumpsysOutput = dumpsys, FeaturesOutput = features };
        return (new CameraProbe(adb, NullLogger<CameraProbe>.Instance), adb, device);
    }

    [Fact]
    public async Task Kamera_belakang_dengan_flash_dan_zoom_native_dikenali()
    {
        var (probe, _, device) = Create(dumpsys: "== Camera HAL device device@1.1/internal/0 (v3.5) static information: ==\n    Has a flash unit: true\n");
        await using var _ = device;
        var caps = await probe.ProbeAsync("S", CameraFacing.Back, default);
        Assert.Equal("0", caps.CameraId);
        Assert.Equal(TorchSupport.Supported, caps.Torch);
        Assert.Equal(10.0, caps.CameraZoomMax);
    }

    [Fact]
    public async Task Kamera_depan_tanpa_flash_tidak_mendukung_senter()
    {
        var dump = "== Camera HAL device device@1.1/internal/0 (v3.5) static information: ==\n Has a flash unit: true\n== Camera HAL device device@1.1/internal/1 (v3.5) static information: ==\n Has a flash unit: false\n";
        var (probe, _, device) = Create(dumpsys: dump);
        await using var _ = device;
        var caps = await probe.ProbeAsync("S", CameraFacing.Front, default);
        Assert.Equal("1", caps.CameraId);
        Assert.Equal(TorchSupport.Unsupported, caps.Torch);
        Assert.Equal(4.0, caps.CameraZoomMax);
    }

    [Fact]
    public async Task Tanpa_info_per_kamera_cadangan_fitur_perangkat_hanya_untuk_kamera_belakang()
    {
        var (probe, _, device) = Create(features: "feature:android.hardware.camera.flash\n");
        await using var _ = device;
        Assert.Equal(TorchSupport.Supported, (await probe.ProbeAsync("S", CameraFacing.Back, default)).Torch);
        Assert.Equal(TorchSupport.Unsupported, (await probe.ProbeAsync("S", CameraFacing.Front, default)).Torch);
    }

    [Fact]
    public async Task Tanpa_info_apa_pun_senter_dianggap_tidak_didukung()
    {
        var (probe, _, device) = Create();
        await using var _ = device;
        Assert.Equal(TorchSupport.Unsupported, (await probe.ProbeAsync("S", CameraFacing.Back, default)).Torch);
    }

    [Fact]
    public async Task Kamera_tanpa_zoom_range_tidak_punya_zoom_native()
    {
        var (probe, _, device) = Create(list: "    --camera-id=0    (back, 4000x3000, fps={30})\n");
        await using var _ = device;
        Assert.Equal(1.0, (await probe.ProbeAsync("S", CameraFacing.Back, default)).CameraZoomMax);
    }

    [Fact]
    public async Task Arah_yang_tidak_ada_menghasilkan_Unavailable()
    {
        var (probe, _, device) = Create(list: "    --camera-id=0    (back, 4000x3000, fps={30}, zoom-range=[1, 5])\n");
        await using var _ = device;
        Assert.Equal(CameraCapabilities.Unavailable, await probe.ProbeAsync("S", CameraFacing.Front, default));
    }

    [Fact]
    public async Task Hasil_disimpan_per_perangkat_sehingga_tidak_memanggil_adb_berulang()
    {
        var (probe, adb, device) = Create();
        await using var _ = device;
        await probe.ProbeAsync("S", CameraFacing.Back, default);
        await probe.ProbeAsync("S", CameraFacing.Front, default);
        Assert.Equal(1, adb.ListCamerasCalls);
        await probe.ProbeAsync("LAIN", CameraFacing.Back, default);
        Assert.Equal(2, adb.ListCamerasCalls);
    }

    [Fact]
    public async Task Pemeriksaan_yang_gagal_tidak_disimpan_dan_dicoba_lagi()
    {
        var (probe, adb, device) = Create();
        await using var _ = device;
        adb.ListCamerasFails = true;
        await Assert.ThrowsAsync<StreamingException>(() => probe.ProbeAsync("S", CameraFacing.Back, default));
        adb.ListCamerasFails = false;
        Assert.Equal("0", (await probe.ProbeAsync("S", CameraFacing.Back, default)).CameraId);
    }
}
