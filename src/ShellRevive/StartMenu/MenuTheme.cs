using System.Windows.Media;
using Microsoft.Win32;
using ShellRevive.Core;

namespace ShellRevive.StartMenu;

/// <summary>Colors and brushes for the menu, derived from settings and the Windows theme.</summary>
internal sealed class MenuTheme
{
    public bool IsDark { get; private init; }
    public bool Translucent { get; private init; }
    public Color Accent { get; private init; }

    public Brush LeftBackground { get; private init; } = Brushes.White;
    public Brush RightBackground { get; private init; } = Brushes.White;
    public Brush Foreground { get; private init; } = Brushes.Black;
    public Brush SecondaryForeground { get; private init; } = Brushes.Gray;
    public Brush Hover { get; private init; } = Brushes.LightGray;
    public Brush Separator { get; private init; } = Brushes.LightGray;
    public Brush SearchBackground { get; private init; } = Brushes.White;
    public Brush SearchBorder { get; private init; } = Brushes.Gray;
    public Brush AccentBrush { get; private init; } = Brushes.DodgerBlue;
    public Brush MenuBackground { get; private init; } = Brushes.White;
    public Brush MenuBorder { get; private init; } = Brushes.LightGray;
    public Brush ScrollThumb { get; private init; } = Brushes.Gray;
    public Brush PowerBackground { get; private init; } = Brushes.LightGray;

    /// <summary>A key that changes when anything affecting the visuals changes.</summary>
    public string Signature => $"{IsDark}|{Translucent}|{Accent}";

    public static MenuTheme Create(StartMenuSettings s, bool translucent)
    {
        bool dark = s.Theme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => !ReadAppsUseLightTheme(),
        };
        var accent = s.UseAccentColor ? ReadAccentColor() : (dark ? Color.FromRgb(0x60, 0x60, 0x60) : Color.FromRgb(0x90, 0x90, 0x90));
        // Mostly opaque tint over the acrylic: still readable if the backdrop silently fails to render.
        byte a = !translucent ? (byte)0xFF : dark ? (byte)0xD0 : (byte)0xE0;

        Color left = dark ? Color.FromArgb(a, 0x2B, 0x2B, 0x2B) : Color.FromArgb(a, 0xFA, 0xFA, 0xFA);
        Color right = dark ? Color.FromArgb(a, 0x1E, 0x1E, 0x1E) : Color.FromArgb(a, 0xE9, 0xEB, 0xEE);
        Color fg = dark ? Color.FromRgb(0xF2, 0xF2, 0xF2) : Color.FromRgb(0x1A, 0x1A, 0x1A);
        Color fg2 = dark ? Color.FromRgb(0xA8, 0xA8, 0xA8) : Color.FromRgb(0x5F, 0x5F, 0x5F);

        return new MenuTheme
        {
            IsDark = dark,
            Translucent = translucent,
            Accent = accent,
            LeftBackground = Freeze(new SolidColorBrush(left)),
            RightBackground = Freeze(new SolidColorBrush(right)),
            Foreground = Freeze(new SolidColorBrush(fg)),
            SecondaryForeground = Freeze(new SolidColorBrush(fg2)),
            Hover = Freeze(new SolidColorBrush(s.UseAccentColor
                ? Color.FromArgb(dark ? (byte)0x66 : (byte)0x40, accent.R, accent.G, accent.B)
                : (dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0, 0, 0)))),
            Separator = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0, 0, 0))),
            SearchBackground = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Colors.White)),
            SearchBorder = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x45, 0x45, 0x45) : Color.FromRgb(0xC8, 0xC8, 0xC8))),
            AccentBrush = Freeze(new SolidColorBrush(accent)),
            MenuBackground = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x2C, 0x2C, 0x2C) : Color.FromRgb(0xF9, 0xF9, 0xF9))),
            MenuBorder = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x48, 0x48, 0x48) : Color.FromRgb(0xD5, 0xD5, 0xD5))),
            ScrollThumb = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x60, 0, 0, 0))),
            PowerBackground = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0))),
        };
    }

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    public static bool ReadAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v != 0;
        }
        catch { }
        return true;
    }

    /// <summary>True when "Transparency effects" is on in Windows settings.</summary>
    public static bool ReadTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("EnableTransparency") is int v) return v != 0;
        }
        catch { }
        return true;
    }

    public static Color ReadAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            object? v = key?.GetValue("AccentColor");
            if (v is int abgr)
            {
                uint u = unchecked((uint)abgr);
                return Color.FromRgb((byte)(u & 0xFF), (byte)((u >> 8) & 0xFF), (byte)((u >> 16) & 0xFF));
            }
        }
        catch { }
        try
        {
            if (Native.DwmGetColorizationColor(out uint argb, out _) == 0)
                return Color.FromRgb((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
        }
        catch { }
        return Color.FromRgb(0x00, 0x78, 0xD4);
    }
}
