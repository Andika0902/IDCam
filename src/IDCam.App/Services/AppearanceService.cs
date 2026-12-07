using ThemeMode = IDCam.Core.Settings.ThemeMode;
using System.Windows;
using System.Windows.Threading;
using IDCam.App.Localization;
using IDCam.App.Views;
using IDCam.Core.Settings;
using Microsoft.Win32;

namespace IDCam.App.Services;

/// <summary>Menerapkan tema, bahasa, dan skala UI. Pratinjau tema bersifat sementara dan tidak menyentuh pengaturan yang tersimpan.</summary>
public interface IAppearanceService
{
    /// <summary>Menerapkan tema untuk sementara (draf di jendela Pengaturan). Aman dipanggil dari thread mana pun.</summary>
    void PreviewTheme(ThemeMode mode);

    /// <summary>Menerapkan tema, bahasa, dan skala dari pengaturan tersimpan. Aman dipanggil dari thread mana pun.</summary>
    void Apply(AppSettings settings);
}

public static class ThemeResolver
{
    /// <summary>True bila tema efektif adalah Terang. Mode Sistem bertanya ke <paramref name="systemIsLight"/> (preferensi aplikasi Windows).</summary>
    public static bool IsLight(ThemeMode mode, Func<bool> systemIsLight) => mode switch
    {
        ThemeMode.Light => true,
        ThemeMode.System => systemIsLight(),
        _ => false
    };
}

public sealed class AppearanceService : IAppearanceService, IDisposable
{
    private const string DarkPalette = "pack://application:,,,/Themes/Palette.Dark.xaml";
    private const string LightPalette = "pack://application:,,,/Themes/Palette.Light.xaml";

    private static volatile bool _currentIsLight;

    private readonly Dispatcher _dispatcher;
    private ThemeMode _mode = ThemeMode.Dark;
    private bool? _appliedLight;

    public AppearanceService()
    {
        _dispatcher = Application.Current.Dispatcher;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Tema terang yang sedang tampil; dipakai jendela baru untuk menyetel title bar.</summary>
    public static bool CurrentIsLight => _currentIsLight;

    public void PreviewTheme(ThemeMode mode) => OnUi(() =>
    {
        _mode = mode;
        ApplyTheme();
    });

    public void Apply(AppSettings settings) => OnUi(() =>
    {
        _mode = settings.ThemeMode;
        ApplyTheme();
        Loc.SetLanguage(settings.Language);
        UiScaleHost.Set(UiScale.ToFactor(settings.UiScalePercent));
    });

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        OnUi(() => { if (_mode == ThemeMode.System) ApplyTheme(); });
    }

    private void ApplyTheme()
    {
        var light = ThemeResolver.IsLight(_mode, SystemIsLight);
        if (_appliedLight == light) return;
        _appliedLight = light;
        _currentIsLight = light;

        // Kamus palet selalu di indeks 0 (lihat App.xaml). Mengganti kamus memaksa seluruh DynamicResource dievaluasi ulang.
        var palette = new ResourceDictionary { Source = new Uri(light ? LightPalette : DarkPalette, UriKind.Absolute) };
        Application.Current.Resources.MergedDictionaries[0] = palette;

        foreach (Window window in Application.Current.Windows)
            DarkTitleBar.Apply(window, useDark: !light);
    }

    /// <summary>Preferensi tema aplikasi Windows. Bila tidak terbaca, dianggap Gelap (tema bawaan IDCam).</summary>
    private static bool SystemIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }
}
