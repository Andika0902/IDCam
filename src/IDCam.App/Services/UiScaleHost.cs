using System.Windows;
using System.Windows.Media;

namespace IDCam.App.Services;

/// <summary>
/// Menerapkan faktor Skala UI ke jendela. Skala memakai LayoutTransform pada konten akar (tata letak ikut berubah, tidak sekadar membesarkan gambar),
/// dan MinWidth/MinHeight jendela ikut dikalikan agar kontrol tidak terpotong saat faktor besar.
/// </summary>
public static class UiScaleHost
{
    public static double Factor { get; private set; } = 1.0;

    private static event Action? Changed;

    public static void Set(double factor)
    {
        if (Math.Abs(factor - Factor) < 1e-6) return;
        Factor = factor;
        Changed?.Invoke();
    }

    /// <summary>Panggil di konstruktor jendela, sesudah InitializeComponent.</summary>
    public static void Attach(Window window)
    {
        var baseMinWidth = window.MinWidth;
        var baseMinHeight = window.MinHeight;

        void Apply()
        {
            if (window.Content is FrameworkElement root)
                root.LayoutTransform = Math.Abs(Factor - 1.0) < 1e-6 ? Transform.Identity : new ScaleTransform(Factor, Factor);
            window.MinWidth = baseMinWidth * Factor;
            window.MinHeight = baseMinHeight * Factor;
        }

        Apply();
        Action handler = Apply;
        Changed += handler;
        window.Closed += (_, _) => Changed -= handler;
    }
}
