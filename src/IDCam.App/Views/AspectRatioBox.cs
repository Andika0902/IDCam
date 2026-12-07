using System.Windows;
using System.Windows.Controls;

namespace IDCam.App.Views;

/// <summary>
/// Membatasi satu anak ke rasio tetap (lebar / tinggi) di dalam ruang yang tersedia, dipusatkan. Ratio 0 berarti tidak ada batas:
/// anak mengikuti ukurannya sendiri (mode Asli). Tidak menyentuh stream atau decoder; hanya mengatur area tampil.
/// </summary>
public sealed class AspectRatioBox : Decorator
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(AspectRatioBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    /// <summary>Ukuran terbesar berrasio <paramref name="ratio"/> yang muat di <paramref name="available"/>. Sumbu tak hingga mengikuti sumbu lainnya.</summary>
    public static Size Fit(Size available, double ratio)
    {
        if (ratio <= 0 || double.IsNaN(ratio) || double.IsInfinity(ratio)) return available;
        var w = available.Width;
        var h = available.Height;
        if (double.IsInfinity(w) && double.IsInfinity(h)) return available;
        if (double.IsInfinity(w)) return new Size(h * ratio, h);
        if (double.IsInfinity(h)) return new Size(w, w / ratio);
        return w / h > ratio ? new Size(h * ratio, h) : new Size(w, w / ratio);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        var ratio = Ratio;
        if (ratio <= 0)
        {
            Child.Measure(constraint);
            return Child.DesiredSize;
        }

        if (double.IsInfinity(constraint.Width) && double.IsInfinity(constraint.Height))
        {
            Child.Measure(constraint);
            return Fit(Child.DesiredSize, ratio);
        }

        var size = Fit(constraint, ratio);
        Child.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child is null) return arrangeSize;
        var ratio = Ratio;
        if (ratio <= 0)
        {
            Child.Arrange(new Rect(0, 0, arrangeSize.Width, arrangeSize.Height));
            return arrangeSize;
        }

        var size = Fit(arrangeSize, ratio);
        Child.Arrange(new Rect((arrangeSize.Width - size.Width) / 2, (arrangeSize.Height - size.Height) / 2, size.Width, size.Height));
        return arrangeSize;
    }
}
