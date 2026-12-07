using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace IDCam.App.Localization;

/// <summary>Penghubung binding ke <see cref="Loc"/>; memberi tahu seluruh elemen XAML saat bahasa berganti.</summary>
public sealed class LocSource : INotifyPropertyChanged
{
    public static LocSource Instance { get; } = new();

    private LocSource() => Loc.LanguageChanged += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Loc.Get(key);
}

/// <summary>Pemakaian di XAML: <c>Text="{loc:Loc Display_Title}"</c>. Kunci memakai garis bawah, bukan titik, agar aman sebagai path indexer.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = LocSource.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
