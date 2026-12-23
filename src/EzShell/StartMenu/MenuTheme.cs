using System.Windows.Media;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Sizes for the menu's Size setting (Normal = the original layout). Logical pixels (DIPs).
/// </summary>
internal sealed record MenuMetrics(
    double MenuWidth, double MenuHeight, double LeftWidth,
    double FontSize, double RowScale,
    int BigIcon, int SmallIcon, int SearchBigIcon, int SearchSmallIcon,
    double ControlHeight, double AccountPicture)
{
    public static readonly MenuMetrics Compact = new(396, 500, 240, 12, 0.7, 24, 16, 16, 16, 30, 36);
    public static readonly MenuMetrics Normal = new(430, 560, 262, 13, 1.0, 32, 16, 24, 16, 34, 44);
    public static readonly MenuMetrics Large = new(500, 660, 304, 15, 1.25, 40, 20, 32, 20, 40, 52);

    public static MenuMetrics For(MenuSize size) => size switch
    {
        MenuSize.Compact => Compact,
        MenuSize.Large => Large,
        _ => Normal,
    };

    /// <summary>Scales a vertical padding/margin for the row density.</summary>
    public double V(double v) => Math.Round(v * RowScale);
    /// <summary>Scales a font size relative to the Normal size (13).</summary>
    public double Font(double normal) => Math.Round(normal * FontSize / 13.0 * 2) / 2;
}

/// <summary>Colors and brushes for the menu, derived from settings and the Windows theme.</summary>
internal sealed class MenuTheme
{
    public MenuMetrics Metrics { get; private init; } = MenuMetrics.Normal;
    private string _signature = "";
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
    public string Signature => _signature;

    private static (bool dark, Color accent) ReadInputs(StartMenuSettings s)
    {
        bool dark = s.Theme switch
        {
            MenuThemeMode.Dark => true,
            MenuThemeMode.Light => false,
            _ => !ReadAppsUseLightTheme(),
        };
        var accent = s.UseAccentColor ? ReadAccentColor() : (dark ? Color.FromRgb(0x60, 0x60, 0x60) : Color.FromRgb(0x90, 0x90, 0x90));
        return (dark, accent);
    }

    private static string MakeSignature(StartMenuSettings s, bool translucent, bool dark, Color accent) =>
        $"{dark}|{translucent}|{accent}|{s.UseAccentColor}|{s.Size}";

    /// <summary>
    /// The signature the theme would have now (a few registry reads, no brushes): lets the menu reuse its
    /// theme and UI on every open and rebuild only when Windows' theme or accent color changed.
    /// </summary>
    public static string CurrentSignature(StartMenuSettings s, bool translucent)
    {
        var (dark, accent) = ReadInputs(s);
        return MakeSignature(s, translucent, dark, accent);
    }

    public static MenuTheme Create(StartMenuSettings s, bool translucent)
    {
        var (dark, accent) = ReadInputs(s);
        // Tint over the blurred backdrop. At 0xD0/0xE0 (81-88% opaque) the menu read as a solid colour, so
        // the translucent option looked like it did nothing; this lets the blurred desktop show through while
        // text stays readable (the backdrop blurs and the tint evens out what is behind).
        byte a = !translucent ? (byte)0xFF : dark ? (byte)0xA8 : (byte)0xB8;

        Color left = dark ? Color.FromArgb(a, 0x2B, 0x2B, 0x2B) : Color.FromArgb(a, 0xFA, 0xFA, 0xFA);
        Color right = dark ? Color.FromArgb(a, 0x1E, 0x1E, 0x1E) : Color.FromArgb(a, 0xE9, 0xEB, 0xEE);
        Color fg = dark ? Color.FromRgb(0xF2, 0xF2, 0xF2) : Color.FromRgb(0x1A, 0x1A, 0x1A);
        Color fg2 = dark ? Color.FromRgb(0xA8, 0xA8, 0xA8) : Color.FromRgb(0x5F, 0x5F, 0x5F);

        return new MenuTheme
        {
            _signature = MakeSignature(s, translucent, dark, accent),
            Metrics = MenuMetrics.For(s.Size),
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
