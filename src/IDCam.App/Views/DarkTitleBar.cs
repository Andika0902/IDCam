using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using IDCam.App.Services;

namespace IDCam.App.Views;

/// <summary>Title bar mengikuti tema (gelap atau terang). Gagal diam-diam di Windows yang lebih lama.</summary>
internal static class DarkTitleBar
{
    private const int DwmUseImmersiveDarkMode = 20; // Windows 10 2004+ dan Windows 11

    /// <summary>Dipanggil jendela di OnSourceInitialized; memakai tema yang sedang aktif.</summary>
    public static void Apply(Window window) => Apply(window, useDark: !AppearanceService.CurrentIsLight);

    public static void Apply(Window window, bool useDark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;   // jendela belum punya HWND; OnSourceInitialized akan memanggil Apply(window)
        var enabled = useDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
