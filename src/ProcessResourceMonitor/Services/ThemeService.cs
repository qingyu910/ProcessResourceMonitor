using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ProcessResourceMonitor.Services;

public enum AppTheme
{
    Light,
    Dark
}

public static class ThemeService
{
    public static AppTheme Current { get; private set; } = AppTheme.Light;
    public static event Action? ThemeChanged;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(AppTheme theme, Window? window = null)
    {
        var app = Application.Current;
        if (app is null) return;

        var source = theme == AppTheme.Dark
            ? "Resources/Themes/DarkTheme.xaml"
            : "Resources/Themes/LightTheme.xaml";

        var dicts = app.Resources.MergedDictionaries;
        var old = dicts.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)));

        var next = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };
        if (old is not null)
        {
            var index = dicts.IndexOf(old);
            dicts[index] = next;
        }
        else
        {
            dicts.Insert(0, next);
        }

        Current = theme;
        if (window is not null)
            ApplyWindowChrome(window, theme);

        ThemeChanged?.Invoke();
    }

    public static void AttachWindow(Window window)
    {
        window.SourceInitialized += (_, _) => ApplyWindowChrome(window, Current);
    }

    public static void ApplyWindowChrome(Window window, AppTheme theme)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var dark = theme == AppTheme.Dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
        }
        catch
        {
            // 老系统不支持 DWM 属性时保持系统标题栏
        }
    }

    public static SolidColorBrush Brush(string key)
    {
        return Application.Current.TryFindResource(key) as SolidColorBrush
               ?? new SolidColorBrush(Colors.Transparent);
    }

    public static string Hex(string key)
    {
        var c = Brush(key).Color;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    public static AppTheme FromSettings(string? value)
    {
        if (string.Equals(value, "dark", StringComparison.OrdinalIgnoreCase))
            return AppTheme.Dark;
        if (string.Equals(value, "light", StringComparison.OrdinalIgnoreCase))
            return AppTheme.Light;
        return AppSettings.SystemUsesLightTheme() ? AppTheme.Light : AppTheme.Dark;
    }
}
