using IDCam.App.Localization;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using IDCam.Streaming.Processing;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>Saklar utama Filter di <see cref="FilterViewModel"/>: default OFF, tidak menyentuh nilai slider, tidak ikut Reset, dan hanya mengatur pipeline.</summary>
[Collection("Loc")]
public sealed class FilterMasterToggleTests : IDisposable
{
    private sealed class Rig : IDisposable
    {
        public List<FilterSettings> Applied { get; } = new();
        public List<FilterSettings> Persisted { get; } = new();
        public List<bool> EnabledCalls { get; } = new();
        public FilterViewModel Vm { get; }

        public Rig(int debounceMs = 60)
            => Vm = new FilterViewModel(f => { lock (Applied) Applied.Add(f); }, f => { lock (Persisted) Persisted.Add(f); },
                TimeSpan.FromMilliseconds(debounceMs), on => EnabledCalls.Add(on));

        public void Dispose() => Vm.Dispose();
    }

    public FilterMasterToggleTests() => Loc.SetLanguage(AppLanguage.Indonesian);

    public void Dispose() => Loc.SetLanguage(AppLanguage.Indonesian);

    private static readonly FilterSettings Chosen = new() { Brightness = 20, Contrast = 140, Saturation = 60, Temperature = -15, Sharpness = 45, Gamma = 1.25 };

    // ---- 1. default OFF

    [Fact]
    public void Filter_default_OFF_dan_pembuatan_tidak_memanggil_pipeline()
    {
        using var rig = new Rig();
        Assert.False(rig.Vm.IsEnabled);
        Assert.Equal("OFF", rig.Vm.StatusText);
        Assert.Empty(rig.EnabledCalls);
        Assert.Empty(rig.Applied);
    }

    [Fact]
    public void Status_ON_tidak_berasal_dari_pengaturan_tersimpan_sehingga_selalu_OFF_saat_aplikasi_dijalankan()
    {
        using var rig = new Rig();
        rig.Vm.Load(Chosen);                                // pengaturan tersimpan hanya membawa nilai parameter
        Assert.False(rig.Vm.IsEnabled);
        Assert.Empty(rig.EnabledCalls);
        Assert.DoesNotContain(typeof(FilterSettings).GetProperties(), p => p.PropertyType == typeof(bool) && p.Name.Contains("Enabled", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(AppSettings).GetProperties(), p => p.Name.Contains("FilterEnabled", StringComparison.OrdinalIgnoreCase));
    }

    // ---- toggle

    [Fact]
    public void Toggle_meneruskan_status_ke_pipeline_dan_memberi_tahu_UI()
    {
        using var rig = new Rig();
        var changed = new List<string?>();
        rig.Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        rig.Vm.IsEnabled = true;
        Assert.True(rig.Vm.IsEnabled);
        Assert.Equal("ON", rig.Vm.StatusText);
        Assert.Contains("IsEnabled", changed);
        Assert.Contains("StatusText", changed);

        rig.Vm.IsEnabled = false;
        Assert.Equal(new[] { true, false }, rig.EnabledCalls);
        Assert.Equal("OFF", rig.Vm.StatusText);
    }

    [Fact]
    public void Nilai_yang_sama_tidak_memanggil_pipeline_lagi()
    {
        using var rig = new Rig();
        rig.Vm.IsEnabled = true;
        rig.Vm.IsEnabled = true;
        Assert.Single(rig.EnabledCalls);
    }

    [Fact]
    public async Task Toggle_tidak_menyimpan_apa_pun_ke_pengaturan()
    {
        using var rig = new Rig(debounceMs: 30);
        rig.Vm.IsEnabled = true;
        rig.Vm.IsEnabled = false;
        await Task.Delay(150);
        Assert.Empty(rig.Persisted);
    }

    // ---- 3. slider saat OFF / ON

    [Fact]
    public void Saat_OFF_slider_terkunci_dan_nilai_tidak_berubah_dari_binding_mana_pun()
    {
        using var rig = new Rig();
        rig.Vm.Load(Chosen);
        rig.Applied.Clear();

        rig.Vm.Brightness = 99; rig.Vm.Contrast = 1; rig.Vm.Saturation = 1; rig.Vm.Temperature = 1; rig.Vm.Sharpness = 1; rig.Vm.Gamma = 1.9;

        Assert.False(rig.Vm.IsEnabled);
        Assert.False(rig.Vm.AreControlsEnabled);
        Assert.Equal(Chosen, rig.Vm.Current);               // nilai tetap terlihat dan tidak berubah
        Assert.Empty(rig.Applied);
    }

    // ---- 4. OFF lalu ON tidak menghapus nilai

    [Fact]
    public void Mematikan_dan_menyalakan_lagi_tidak_menghapus_atau_mereset_nilai_slider()
    {
        using var rig = new Rig();
        var vm = rig.Vm;
        vm.IsEnabled = true;                                // slider hanya bisa diubah saat ON
        vm.Brightness = 20; vm.Contrast = 140; vm.Saturation = 60; vm.Temperature = -15; vm.Sharpness = 45; vm.Gamma = 1.25;
        var appliedBefore = rig.Applied.Count;

        vm.IsEnabled = false;
        Assert.Equal(Chosen, vm.Current);
        vm.IsEnabled = true;

        Assert.Equal(Chosen, vm.Current);
        Assert.Equal("+20", vm.BrightnessText);
        Assert.Equal("140%", vm.ContrastText);
        Assert.Equal("1.25", vm.GammaText);
        Assert.Equal(appliedBefore, rig.Applied.Count);     // toggle tidak mengirim ulang atau mengganti nilai
    }

    // ---- 5. Reset tidak mengubah ON/OFF

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reset_Filters_mengembalikan_nilai_ke_netral_tanpa_mengubah_status_ON_OFF(bool enabled)
    {
        using var rig = new Rig(debounceMs: 5000);
        var vm = rig.Vm;
        vm.Load(Chosen);
        vm.IsEnabled = enabled;
        rig.EnabledCalls.Clear();
        Assert.True(vm.ResetCommand.CanExecute(null));

        vm.ResetCommand.Execute(null);

        Assert.True(vm.Current.IsDefault);
        Assert.Equal(enabled, vm.IsEnabled);                // tidak otomatis menyala atau mati
        Assert.Empty(rig.EnabledCalls);                     // dan pipeline tidak dihubungi soal ON/OFF
        Assert.Equal("ON".Equals(vm.StatusText), enabled);
        Assert.Equal(FilterSettings.Default, rig.Persisted.Single());
    }

    [Fact]
    public void Memuat_pengaturan_tersimpan_tidak_mengubah_status_ON_OFF()
    {
        using var rig = new Rig();
        rig.Vm.IsEnabled = true;
        rig.Vm.Load(FilterSettings.Default);                // mis. "Pulihkan default" di Pengaturan
        Assert.True(rig.Vm.IsEnabled);
    }

    // ---- 6. hanya pipeline yang tersentuh

    [Fact]
    public void Toggle_hanya_mengatur_pipeline_dan_tidak_menyentuh_streamer_atau_sesi()
    {
        var streamer = new FakeStreamer();
        using var pipeline = new FramePipeline((_, _, _) => { });
        using var vm = new FilterViewModel(f => pipeline.Filters = f, _ => { }, applyEnabled: on => pipeline.FiltersEnabled = on);   // seperti di CameraViewModel

        Assert.False(pipeline.FiltersEnabled);              // selaras dengan ViewModel sejak awal
        vm.IsEnabled = true;
        vm.Brightness = 30;
        vm.IsEnabled = false;
        for (var i = 0; i < 10; i++) vm.IsEnabled = !vm.IsEnabled;
        vm.IsEnabled = true;

        Assert.True(pipeline.FiltersEnabled);
        Assert.Equal(30, pipeline.Filters.Brightness);
        Assert.Equal(0, streamer.StartCalls);
        Assert.Equal(0, streamer.SwitchCalls);
        Assert.Equal(0, streamer.StopCalls);
        Assert.Empty(streamer.TorchRequests);
        Assert.Empty(streamer.ZoomRequests);
    }

    // ---- lokalisasi

    [Fact]
    public void Label_dan_status_toggle_ada_di_bahasa_Indonesia_dan_Inggris_dan_status_mengikuti_bahasa()
    {
        foreach (var key in new[] { "Cam_Filter", "Cam_FilterOn", "Cam_FilterOff", "Cam_FilterToggleAria", "Cam_ResizeAria" })
        {
            Assert.True(StringsId.Table.TryGetValue(key, out var id) && !string.IsNullOrWhiteSpace(id), $"{key} (Indonesia)");
            Assert.True(StringsEn.Table.TryGetValue(key, out var en) && !string.IsNullOrWhiteSpace(en), $"{key} (Inggris)");
        }

        using var rig = new Rig();
        var changed = new List<string?>();
        rig.Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        rig.Vm.IsEnabled = true;
        Loc.SetLanguage(AppLanguage.English);
        rig.Vm.OnLanguageChanged();
        Assert.Equal(StringsEn.Table["Cam_FilterOn"], rig.Vm.StatusText);
        Assert.Contains("StatusText", changed);
        rig.Vm.IsEnabled = false;
        Assert.Equal(StringsEn.Table["Cam_FilterOff"], rig.Vm.StatusText);
        Loc.SetLanguage(AppLanguage.Indonesian);
        Assert.Equal(StringsId.Table["Cam_FilterOff"], rig.Vm.StatusText);
    }
}
