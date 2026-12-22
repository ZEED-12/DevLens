using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DevLens.Desktop;

/// <summary>فاتح وداكن. أول مرة يتبع إعداد ويندوز، وبعدها اختيار المستخدم.</summary>
public static class Theme
{
    public static bool Dark { get; private set; } public static event Action? Changed;
    static readonly Dictionary<string, (string L, string D)> C = new()
    {
        ["Bg"] = ("#F5F5F7", "#111113"), ["Panel"] = ("#FFFFFF", "#1C1C1F"), ["Panel2"] = ("#EDEDF1", "#2C2C31"), ["Line"] = ("#DCDCE2", "#3A3A41"), ["Fg"] = ("#1D1D1F", "#F5F5F7"), ["Dim"] = ("#62626A", "#A8A8B2"), ["Accent"] = ("#0068D6", "#5AAEFF"), ["AccentFill"] = ("#0068D6", "#0A6FE0"),
        ["Ok"] = ("#1B7F3B", "#4CD07D"), ["Warn"] = ("#965300", "#F5B14C"), ["Teal"] = ("#08757C", "#5AC8D0"), ["Ai"] = ("#8134C9", "#C79BFA"), ["Off"] = ("#72727A", "#8E8E98"), ["SoftBlue"] = ("#E3EFFD", "#17314F"), ["SoftGreen"] = ("#E1F5E7", "#173A25"), ["SoftOrange"] = ("#FFF0DC", "#40300F"), ["Thumb"] = ("#B9B9C2", "#55555F"),
    };
    public static bool WindowsDark() { try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; } catch (Exception e) when (e is System.Security.SecurityException or System.IO.IOException) { return false; } }
    public static SolidColorBrush Pick(string light, string dark) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Dark ? dark : light)); b.Freeze(); return b; }
    public static void Set(bool dark, Window? w = null) { Dark = dark; foreach (var (k, v) in C) Application.Current.Resources[k] = Pick(v.L, v.D); if (w != null) TitleBar(w); Changed?.Invoke(); }
    public static void TitleBar(Window w) { var h = new WindowInteropHelper(w).Handle; if (h == IntPtr.Zero) return; int v = Dark ? 1 : 0; _ = DwmSetWindowAttribute(h, 20, ref v, 4); }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
}
