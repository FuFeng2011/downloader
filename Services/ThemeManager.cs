using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace FufengNext.Services;

public static class ThemeManager
{
    static ResourceDictionary? _palette; static bool _dark; static Color _accent; static string _signature = "";
    public static bool IsDark => _dark;
    public static Color Accent => _accent;
    public static void Apply(bool force = false)
    {
        bool dark = SystemIsDark();
        var accent = ReadAccent();
        string sig = (dark ? "d" : "l") + accent.ToString();
        if (!force && sig == _signature && _palette != null) return;
        _dark = dark; _accent = accent; _signature = sig;
        try { ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Acrylic, true); } catch { try { ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light); } catch { } }
        var app = Application.Current; if (app == null) return;
        var uri = new Uri($"Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative);
        var next = new ResourceDictionary { Source = uri };
        if (_palette != null) app.Resources.MergedDictionaries.Remove(_palette);
        app.Resources.MergedDictionaries.Add(next); _palette = next;
        var surface = dark ? Color.FromRgb(0x2D, 0x2D, 0x2D) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        var accentFg = EnsureContrast(accent, surface, dark);
        var white = Color.FromRgb(255, 255, 255); var ink = Color.FromRgb(12, 12, 12);
        var onAccent = Contrast(white, accent) >= Contrast(ink, accent) ? white : ink;
        var hover = dark ? Lighten(accent, 0.14) : Lighten(accent, 0.08);
        var pressed = Darken(accent, 0.12);
        var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.9, 1) };
        grad.GradientStops.Add(new GradientStop(Lighten(accent, 0.10), 0)); grad.GradientStops.Add(new GradientStop(accent, 1));
        var soft = Color.FromArgb(dark ? (byte)0x42 : (byte)0x1F, accent.R, accent.G, accent.B);
        var softHover = Color.FromArgb(dark ? (byte)0x59 : (byte)0x2E, accent.R, accent.G, accent.B);
        var pal = app.Resources;
        pal["AccentColor"] = accent;
        pal["AccentBrush"] = Freeze(new SolidColorBrush(accent));
        pal["AccentHoverBrush"] = Freeze(new SolidColorBrush(hover));
        pal["AccentPressedBrush"] = Freeze(new SolidColorBrush(pressed));
        pal["AccentForegroundBrush"] = Freeze(new SolidColorBrush(accentFg));
        pal["AccentTextBrush"] = Freeze(new SolidColorBrush(onAccent));
        pal["AccentSoftBrush"] = Freeze(new SolidColorBrush(soft));
        pal["AccentSoftHoverBrush"] = Freeze(new SolidColorBrush(softHover));
        pal["PrimaryFillBrush"] = grad; grad.Freeze();
        pal["AccentGlow"] = new DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 0, Opacity = dark ? 0.5 : 0.32 };
        pal["CardShadow"] = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = dark ? 0.30 : 0.12 };
        pal["CardShadowHover"] = new DropShadowEffect { Color = accent, BlurRadius = 22, ShadowDepth = 2, Direction = 270, Opacity = dark ? 0.28 : 0.20 };
    }
    static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
    public static bool SystemIsDark()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); var v = k?.GetValue("AppsUseLightTheme"); return v is int i && i == 0; } catch { return false; }
    }
    public static Color ReadAccent()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"); if (k?.GetValue("AccentColor") is int v) { var c = Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF)); if (c.R + c.G + c.B > 30) return c; } } catch { }
        return Color.FromRgb(0, 120, 212);
    }
    public static double RelativeLuminance(Color c) { double R = Lin(c.R / 255.0), G = Lin(c.G / 255.0), B = Lin(c.B / 255.0); return 0.2126 * R + 0.7152 * G + 0.0722 * B; }
    static double Lin(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    public static double Contrast(Color a, Color b) { double x = RelativeLuminance(a), y = RelativeLuminance(b); if (x < y) (x, y) = (y, x); return (x + 0.05) / (y + 0.05); }
    public static Color Lighten(Color c, double amount) => Color.FromRgb((byte)Math.Round(c.R + (255 - c.R) * amount), (byte)Math.Round(c.G + (255 - c.G) * amount), (byte)Math.Round(c.B + (255 - c.B) * amount));
    public static Color Darken(Color c, double amount) => Color.FromRgb((byte)Math.Round(c.R * (1 - amount)), (byte)Math.Round(c.G * (1 - amount)), (byte)Math.Round(c.B * (1 - amount)));
    public static Color EnsureContrast(Color c, Color background, bool dark)
    {
        var result = c; for (int i = 0; i < 40 && Contrast(result, background) < 4.5; i++) result = dark ? Lighten(result, 0.08) : Darken(result, 0.08); return result;
    }
}
