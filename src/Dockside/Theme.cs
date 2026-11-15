using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Dockside;

/// <summary>Light or dark colours, following Windows' app setting when Dockside starts.</summary>
public static class Theme
{
    public static bool Dark { get; private set; }

    public static void Apply(ResourceDictionary r)
    {
        Dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        var colours = Dark
            ? new[] { "#17191C", "#1F2226", "#262A2F", "#363B42", "#E8EAED", "#9AA3AE", "#4C9AFF", "#0B1220" }
            : new[] { "#F6F7F9", "#ECEEF2", "#FFFFFF", "#D9DDE3", "#1B1F24", "#5F6875", "#1668DC", "#FFFFFF" };
        var keys = new[] { "Bg", "Panel", "Card", "Line", "Text", "SubText", "Accent", "AccentText" };
        for (var i = 0; i < keys.Length; i++) r[keys[i]] = Brush(colours[i]);
    }

    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static Brush Get(string key) => (Brush)Application.Current.Resources[key];

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Makes the window's title bar dark to match (attribute 20 is Windows' "immersive dark mode").</summary>
    public static void TitleBar(Window w)
    {
        if (!Dark) return;
        w.SourceInitialized += (_, _) =>
        {
            var on = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, sizeof(int));
        };
    }
}
