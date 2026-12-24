using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ScopeDesk;

internal static class Theme
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    // Keep native caption controls and Windows snap behavior.
    public static void ApplyCaption(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        int dark = 1, caption = 0x000D1103, text = 0x00F1F5EE, border = 0x00374221;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, 36, ref text, sizeof(int));
        DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
