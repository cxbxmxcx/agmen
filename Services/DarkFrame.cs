using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace Agmen.Services;

/// <summary>
/// A window's title bar in its own color. Windows draws a light one over a dark window unless the
/// window asks. Windows 10 knows only the dark bar, and not the color.
/// </summary>
internal static class DarkFrame
{
    private const int DarkMode = 20, CaptionColor = 35;

    internal static void Apply(Window window, Color color) => window.SourceInitialized += (_, _) =>
    {
        if (SystemParameters.HighContrast) return;
        var handle = new WindowInteropHelper(window).Handle;
        int dark = 1, caption = color.R | color.G << 8 | color.B << 16;
        DwmSetWindowAttribute(handle, DarkMode, ref dark, sizeof(int));
        DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
    };

    internal static void Apply(Window window) => Apply(window, ((SolidColorBrush)window.Background).Color);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
