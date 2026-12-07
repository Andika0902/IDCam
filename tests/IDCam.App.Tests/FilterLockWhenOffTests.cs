using IDCam.App.Localization;
using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>Filter OFF mengunci slider tanpa menghapus nilai; ON memakai nilai yang sama langsung; nilai yang belum tersimpan bisa diambil saat aplikasi ditutup.</summary>
[Collection("Loc")]
public sealed class FilterLockWhenOffTests : IDisposable
{
    private static readonly FilterSettings Chosen = new() { Brightness = 20, Contrast = 140, Saturation = 60, Temperature = -15, Sharpness = 45, Gamma = 1.25 };

    private readonly List<FilterSettings> _applied = new();
    private readonly List<FilterSettings> _persisted = new();
    private readonly FilterViewModel _vm;

    public FilterLockWhenOffTests()
    {
        Loc.SetLanguage(AppLanguage.Indonesian);
        _vm = new FilterViewModel(f => { lock (_applied) _applied.Add(f); }, f => { lock (_persisted) _persisted.Add(f); }, TimeSpan.FromMilliseconds(5000));
    }

    public void Dispose() => _vm.Dispose();

    [Fact]
    public void Default_OFF_mengunci_kontrol_dan_ON_membukanya_dan_UI_diberi_tahu()
    {
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(_vm.AreControlsEnabled);
        _vm.IsEnabled = true;
        Assert.True(_vm.AreControlsEnabled);
        Assert.Contains("AreControlsEnabled", changed);
        _vm.IsEnabled = false;
        Assert.False(_vm.AreControlsEnabled);
    }

    [Fact]
    public void Nilai_yang_tersimpan_tetap_terlihat_saat_OFF_dan_langsung_dipakai_saat_ON_tanpa_penerapan_ulang()
    {
        _vm.Load(Chosen);
        _applied.Clear();
        Assert.False(_vm.IsEnabled);
        Assert.Equal(Chosen, _vm.Current);
        Assert.Equal("+20", _vm.BrightnessText);
        Assert.Equal("140%", _vm.ContrastText);

        _vm.IsEnabled = true;                               // ON
        Assert.Equal(Chosen, _vm.Current);                  // nilai yang sama, tidak direset
        _vm.Brightness = 21;                                // dan kini bisa diubah
        Assert.Equal(21, _vm.Brightness);
    }

    [Fact]
    public void Perubahan_saat_OFF_tidak_dijadwalkan_untuk_disimpan()
    {
        _vm.Load(Chosen);
        _vm.Brightness = 99;
        Assert.False(_vm.TryTakePending(out _));
        Assert.Empty(_persisted);
    }

    [Fact]
    public void Perubahan_slider_yang_menunggu_debounce_bisa_diambil_saat_keluar_sekali_saja()
    {
        _vm.IsEnabled = true;
        _vm.Brightness = 44;
        Assert.Empty(_persisted);                           // debounce 5 dtk belum berjalan

        Assert.True(_vm.TryTakePending(out var snapshot));  // seperti FlushPendingAsync saat OnExit
        Assert.Equal(44, snapshot.Brightness);
        Assert.False(_vm.TryTakePending(out _));            // tidak ada lagi yang tertunda
    }

    [Fact]
    public void Toggle_berulang_tidak_mereset_nilai_dan_Reset_tidak_mengubah_saklar()
    {
        _vm.Load(Chosen);
        for (var i = 0; i < 6; i++) _vm.IsEnabled = !_vm.IsEnabled;
        Assert.Equal(Chosen, _vm.Current);
        _vm.IsEnabled = true;
        _vm.ResetCommand.Execute(null);
        Assert.True(_vm.IsEnabled);
        Assert.True(_vm.Current.IsDefault);
        _vm.IsEnabled = false;
        _vm.Load(Chosen);
        _vm.ResetCommand.Execute(null);
        Assert.False(_vm.IsEnabled);
    }
}
