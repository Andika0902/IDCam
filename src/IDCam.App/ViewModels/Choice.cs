using IDCam.App.Localization;
using IDCam.App.Mvvm;

namespace IDCam.App.ViewModels;

/// <summary>
/// Satu pilihan untuk ListBox/ComboBox. <c>Detail</c> opsional (mis. ukuran piksel), tampil redup di sisi kanan ComboBox.
/// Pilihan yang dibuat lewat <see cref="Localized"/> mengganti labelnya sendiri saat bahasa berganti, tanpa membuat ulang daftar (pilihan tetap terjaga).
/// </summary>
public sealed class Choice<T> : ObservableObject
{
    private readonly string? _labelKey;
    private string _label;

    public Choice(string label, T value, string detail = "")
    {
        _label = label;
        Value = value;
        Detail = detail;
    }

    private Choice(string labelKey, T value, bool localized)
    {
        _ = localized;
        _labelKey = labelKey;
        _label = Loc.Get(labelKey);
        Value = value;
        Detail = string.Empty;
        Loc.LanguageChanged += Refresh;
    }

    public static Choice<T> Localized(string labelKey, T value) => new(labelKey, value, true);

    public string Label { get => _label; private set => SetProperty(ref _label, value); }
    public T Value { get; }
    public string Detail { get; }

    private void Refresh()
    {
        if (_labelKey is not null) Label = Loc.Get(_labelKey);
    }
}
