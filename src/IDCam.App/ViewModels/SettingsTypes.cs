using IDCam.App.Localization;
using IDCam.App.Mvvm;

namespace IDCam.App.ViewModels;

public enum SettingsPage { Quality, VirtualCamera, Display, Connection, About }

/// <summary>Satu entri navigasi samping jendela Pengaturan. <c>Icon</c> adalah glyph Segoe Fluent Icons / MDL2; labelnya mengikuti bahasa aktif.</summary>
public sealed class NavItem : ObservableObject
{
    private readonly string _labelKey;
    private string _label;

    public NavItem(string labelKey, SettingsPage value, string icon)
    {
        _labelKey = labelKey;
        _label = Loc.Get(labelKey);
        Value = value;
        Icon = icon;
        Loc.LanguageChanged += () => Label = Loc.Get(_labelKey);
    }

    public string Label { get => _label; private set => SetProperty(ref _label, value); }
    public SettingsPage Value { get; }
    public string Icon { get; }
}

public enum ComponentState { Checking, Installed, Missing }

/// <summary>Status satu komponen eksternal di halaman Tentang (ADB, scrcpy, FFmpeg). Teksnya dibangun dari status, sehingga ikut berganti bahasa.</summary>
public sealed class ComponentStatus : ObservableObject
{
    private readonly string _nameKey;
    private ComponentState _state = ComponentState.Checking;
    private string? _version;

    public ComponentStatus(string nameKey)
    {
        _nameKey = nameKey;
        Loc.LanguageChanged += () => { OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Text)); };
    }

    public string Name => Loc.Get(_nameKey);

    public string Text => _state switch
    {
        ComponentState.Checking => Loc.Get("Comp_Checking"),
        ComponentState.Missing => Loc.Get("Comp_Missing"),
        _ => string.IsNullOrEmpty(_version) ? Loc.Get("Comp_Installed") : Loc.Get("Comp_InstalledVer", _version)
    };

    public bool IsOk => _state == ComponentState.Installed;

    public void Set(ComponentState state, string? version = null)
    {
        _state = state;
        _version = version;
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsOk));
    }
}
