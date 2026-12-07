using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using Xunit;

namespace IDCam.App.Tests;

public class FilterViewModelTests
{
    private sealed class Rig : IDisposable
    {
        public List<FilterSettings> Applied { get; } = new();
        public List<FilterSettings> Persisted { get; } = new();
        public FilterViewModel Vm { get; }

        // Slider hanya bisa diubah saat Filter ON (saat OFF terkunci, lihat FilterLockWhenOffTests), jadi tes nilai/penyimpanan menyalakannya lebih dulu.
        public Rig(int debounceMs = 60)
        {
            Vm = new FilterViewModel(f => { lock (Applied) Applied.Add(f); }, f => { lock (Persisted) Persisted.Add(f); }, TimeSpan.FromMilliseconds(debounceMs));
            Vm.IsEnabled = true;
        }

        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public void Nilai_awal_adalah_default_dan_teks_menampilkan_nilai_aktual()
    {
        using var rig = new Rig();
        var vm = rig.Vm;
        Assert.True(vm.Current.IsDefault);
        Assert.Equal(0, vm.Brightness);
        Assert.Equal(100, vm.Contrast);
        Assert.Equal(100, vm.Saturation);
        Assert.Equal(0, vm.Temperature);
        Assert.Equal(0, vm.Sharpness);
        Assert.Equal(1.0, vm.Gamma);
        Assert.Equal("0", vm.BrightnessText);
        Assert.Equal("100%", vm.ContrastText);
        Assert.Equal("100%", vm.SaturationText);
        Assert.Equal("0", vm.TemperatureText);
        Assert.Equal("0%", vm.SharpnessText);
        Assert.Equal("1.00", vm.GammaText);
        Assert.Empty(rig.Applied);
    }

    [Fact]
    public void Perubahan_langsung_diterapkan_ke_pipeline_tanpa_menunggu_jeda_simpan()
    {
        using var rig = new Rig(debounceMs: 5000);
        rig.Vm.Brightness = 25;
        Assert.Equal(25, rig.Applied.Single().Brightness);
        Assert.Equal("+25", rig.Vm.BrightnessText);
        Assert.Empty(rig.Persisted);
    }

    [Fact]
    public void Semua_filter_bisa_dipakai_bersamaan_dan_teks_mengikuti()
    {
        using var rig = new Rig();
        var vm = rig.Vm;
        vm.Brightness = -30; vm.Contrast = 140; vm.Saturation = 60; vm.Temperature = 15; vm.Sharpness = 45; vm.Gamma = 1.25;
        Assert.Equal(new FilterSettings { Brightness = -30, Contrast = 140, Saturation = 60, Temperature = 15, Sharpness = 45, Gamma = 1.25 }, vm.Current);
        Assert.Equal(new FilterSettings { Brightness = -30, Contrast = 140, Saturation = 60, Temperature = 15, Sharpness = 45, Gamma = 1.25 }, rig.Applied[^1]);
        Assert.Equal("-30", vm.BrightnessText);
        Assert.Equal("140%", vm.ContrastText);
        Assert.Equal("60%", vm.SaturationText);
        Assert.Equal("+15", vm.TemperatureText);
        Assert.Equal("45%", vm.SharpnessText);
        Assert.Equal("1.25", vm.GammaText);
    }

    [Fact]
    public void Nilai_di_luar_rentang_dijepit_dan_pecahan_dibulatkan()
    {
        using var rig = new Rig();
        var vm = rig.Vm;
        vm.Brightness = 900; Assert.Equal(100, vm.Brightness);
        vm.Brightness = -900; Assert.Equal(-100, vm.Brightness);
        vm.Contrast = -5; Assert.Equal(0, vm.Contrast);
        vm.Contrast = 777; Assert.Equal(200, vm.Contrast);
        vm.Gamma = 9; Assert.Equal(2.0, vm.Gamma);
        vm.Gamma = 0.01; Assert.Equal(0.5, vm.Gamma);
        vm.Gamma = double.NaN; Assert.Equal(1.0, vm.Gamma);
        vm.Saturation = 33.6; Assert.Equal(34, vm.Saturation);
        Assert.True(vm.Current.IsValid);
    }

    [Fact]
    public void Nilai_yang_sama_tidak_memicu_penerapan_ulang()
    {
        using var rig = new Rig();
        rig.Vm.Brightness = 10;
        rig.Vm.Brightness = 10;
        Assert.Single(rig.Applied);
    }

    [Fact]
    public void Reset_mengembalikan_semua_ke_default_menerapkan_dan_menyimpan_seketika()
    {
        using var rig = new Rig(debounceMs: 5000);
        var vm = rig.Vm;
        vm.Brightness = 40; vm.Gamma = 1.6; vm.Sharpness = 80;
        Assert.True(vm.ResetCommand.CanExecute(null));

        vm.ResetCommand.Execute(null);

        Assert.True(vm.Current.IsDefault);
        Assert.True(rig.Applied[^1].IsDefault);
        Assert.Equal(FilterSettings.Default, rig.Persisted.Single());
        Assert.Equal("0", vm.BrightnessText);
        Assert.Equal("1.00", vm.GammaText);
        Assert.False(vm.ResetCommand.CanExecute(null));   // sudah netral
    }

    [Fact]
    public async Task Geser_slider_cepat_menyimpan_sekali_dengan_nilai_terakhir()
    {
        using var rig = new Rig(debounceMs: 80);
        for (var v = 1; v <= 30; v++) rig.Vm.Brightness = v;
        Assert.Equal(30, rig.Applied.Count);                      // setiap langkah tampil di preview
        await Task.Delay(400);
        lock (rig.Persisted)
        {
            Assert.Single(rig.Persisted);                          // tetapi hanya satu penulisan berkas
            Assert.Equal(30, rig.Persisted[0].Brightness);
        }
    }

    [Fact]
    public async Task Memuat_dari_pengaturan_menerapkan_tanpa_menyimpan_ulang()
    {
        using var rig = new Rig(debounceMs: 30);
        rig.Vm.Load(new FilterSettings { Contrast = 120, Gamma = 1.5 });
        Assert.Equal(120, rig.Vm.Contrast);
        Assert.Equal(1.5, rig.Vm.Gamma);
        Assert.Equal(120, rig.Applied.Single().Contrast);
        await Task.Delay(150);
        Assert.Empty(rig.Persisted);
    }

    [Fact]
    public void Memuat_nilai_rusak_dijepit_dan_null_menjadi_default()
    {
        using var rig = new Rig();
        rig.Vm.Load(new FilterSettings { Brightness = 5000, Gamma = double.NaN });
        Assert.True(rig.Vm.Current.IsValid);
        rig.Vm.Load(null!);
        Assert.True(rig.Vm.Current.IsDefault);
    }

    [Fact]
    public async Task Memuat_membatalkan_simpan_tertunda_agar_nilai_lama_tidak_menimpa()
    {
        using var rig = new Rig(debounceMs: 60);
        rig.Vm.Brightness = 50;
        rig.Vm.Load(FilterSettings.Default);   // mis. pengguna menekan "Pulihkan default" di Pengaturan
        await Task.Delay(250);
        Assert.Empty(rig.Persisted);
        Assert.True(rig.Vm.Current.IsDefault);
    }

    [Fact]
    public void Perubahan_memberi_tahu_properti_yang_berubah()
    {
        using var rig = new Rig();
        var changed = new List<string?>();
        rig.Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        rig.Vm.Temperature = 20;
        Assert.Contains("Temperature", changed);
        Assert.Contains("TemperatureText", changed);
    }
}
