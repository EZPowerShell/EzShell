using System.Windows;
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
    /// <summary>Square window corners (Classic skin).</summary>
    public bool SquareCorners { get; private init; }
    public Color Accent { get; private init; }

    public Brush LeftBackground { get; private init; } = Brushes.White;
    public Brush RightBackground { get; private init; } = Brushes.White;
    public Brush Foreground { get; private init; } = Brushes.Black;
    public Brush SecondaryForeground { get; private init; } = Brushes.Gray;
    public Brush Hover { get; private init; } = Brushes.LightGray;
    /// <summary>Text on <see cref="Hover"/>; null = the normal text color stays readable on it.</summary>
    public Brush? HoverForeground { get; private init; }
    /// <summary>Behind programs installed since the last look; null = no color (high contrast), bold text only.</summary>
    public Brush? NewBackground { get; private init; }
    public Brush Separator { get; private init; } = Brushes.LightGray;
    public Brush SearchBackground { get; private init; } = Brushes.White;
    public Brush SearchBorder { get; private init; } = Brushes.Gray;
    public Brush AccentBrush { get; private init; } = Brushes.DodgerBlue;
    public Brush MenuBackground { get; private init; } = Brushes.White;
    public Brush MenuBorder { get; private init; } = Brushes.LightGray;
    public Brush ScrollThumb { get; private init; } = Brushes.Gray;
    public Brush PowerBackground { get; private init; } = Brushes.LightGray;

    private MenuTheme? _right;
    /// <summary>Colors for the right column, which some skins paint differently (white text on glass).</summary>
    public MenuTheme Right { get => _right ?? this; private init => _right = value; }

    /// <summary>A key that changes when anything affecting the visuals changes.</summary>
    public string Signature => _signature;

    private static (bool dark, Color accent) ReadInputs(StartMenuSettings s)
    {
        bool dark = s.Theme switch
        {
            Core.ThemeMode.Dark => true,
            Core.ThemeMode.Light => false,
            _ => !ReadAppsUseLightTheme(),
        };
        var accent = s.UseAccentColor ? ReadAccentColor() : (dark ? Color.FromRgb(0x60, 0x60, 0x60) : Color.FromRgb(0x90, 0x90, 0x90));
        return (dark, accent);
    }

    /// <summary>High contrast themes and the Classic skin are always solid.</summary>
    public static bool AllowsTranslucency(StartMenuSettings s) => !SystemParameters.HighContrast && s.Skin != MenuSkin.Classic;

    private static string MakeSignature(StartMenuSettings s, bool translucent, bool dark, Color accent)
    {
        string colors = SystemParameters.HighContrast
            ? $"HC{SystemColors.WindowColor}{SystemColors.WindowTextColor}{SystemColors.HighlightColor}{SystemColors.HighlightTextColor}"
            : s.Skin == MenuSkin.Custom ? $"{s.CustomBackgroundColor}{s.CustomTextColor}{s.CustomHighlightColor}" : "";
        return $"{dark}|{translucent}|{accent}|{s.UseAccentColor}|{s.Size}|{s.Skin}|{colors}";
    }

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
        string signature = MakeSignature(s, translucent, dark, accent);
        var metrics = MenuMetrics.For(s.Size);
        // The user's contrast theme always wins over a skin.
        if (SystemParameters.HighContrast) return HighContrast(signature, metrics);
        return s.Skin switch
        {
            MenuSkin.Aero => Aero(signature, metrics, translucent),
            MenuSkin.Classic => Classic(signature, metrics),
            MenuSkin.Custom => Custom(signature, metrics, translucent, s),
            _ => Modern(signature, metrics, translucent, s.UseAccentColor, dark, accent),
        };
    }

    /// <summary>
    /// Tint over the blurred backdrop. At 0xD0/0xE0 (81-88% opaque) the menu read as a solid colour, so the
    /// translucent option looked like it did nothing; this lets the blurred desktop show through while text stays
    /// readable (the backdrop blurs and the tint evens out what is behind).
    /// </summary>
    private static byte BackgroundAlpha(bool translucent, bool dark) => !translucent ? (byte)0xFF : dark ? (byte)0xA8 : (byte)0xB8;

    private static MenuTheme Modern(string signature, MenuMetrics metrics, bool translucent, bool useAccent, bool dark, Color accent)
    {
        byte a = BackgroundAlpha(translucent, dark);
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            IsDark = dark,
            Translucent = translucent,
            Accent = accent,
            LeftBackground = dark ? Solid(0x2B2B2B, a) : Solid(0xFAFAFA, a),
            RightBackground = dark ? Solid(0x1E1E1E, a) : Solid(0xE9EBEE, a),
            Foreground = dark ? Solid(0xF2F2F2) : Solid(0x1A1A1A),
            SecondaryForeground = dark ? Solid(0xA8A8A8) : Solid(0x5F5F5F),
            Hover = useAccent ? Solid(accent, dark ? (byte)0x66 : (byte)0x40) : dark ? Solid(0xFFFFFF, 0x30) : Solid(0x000000, 0x1C),
            NewBackground = Solid(0xFFB900, dark ? (byte)0x38 : (byte)0x48),
            Separator = dark ? Solid(0xFFFFFF, 0x30) : Solid(0x000000, 0x24),
            SearchBackground = dark ? Solid(0x1C1C1C) : Solid(0xFFFFFF),
            SearchBorder = dark ? Solid(0x454545) : Solid(0xC8C8C8),
            AccentBrush = Solid(accent),
            MenuBackground = dark ? Solid(0x2C2C2C) : Solid(0xF9F9F9),
            MenuBorder = dark ? Solid(0x484848) : Solid(0xD5D5D5),
            ScrollThumb = dark ? Solid(0xFFFFFF, 0x70) : Solid(0x000000, 0x60),
            PowerBackground = dark ? Solid(0xFFFFFF, 0x28) : Solid(0x000000, 0x14),
        };
    }

    /// <summary>Windows 7: programs on white, links in white on blue glass.</summary>
    private static MenuTheme Aero(string signature, MenuMetrics metrics, bool translucent)
    {
        var accent = Color.FromRgb(0x3C, 0x7F, 0xB1);
        var right = new MenuTheme
        {
            Metrics = metrics,
            IsDark = true,
            Accent = accent,
            Foreground = Solid(0xFFFFFF),
            SecondaryForeground = Solid(0xD5E3F0),
            Hover = Solid(0xFFFFFF, 0x40),
            Separator = Solid(0xFFFFFF, 0x40),
            MenuBackground = Solid(0xFFFFFF),
            MenuBorder = Solid(0x979797),
            PowerBackground = Solid(0xFFFFFF, 0x30),
        };
        // Tooltips use these colors on MenuBackground, so the right column's would be white on white.
        right.TooltipForeground = Solid(0x1E1E1E);
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            Translucent = translucent,
            Accent = accent,
            Right = right,
            LeftBackground = Solid(0xFFFFFF, translucent ? (byte)0xF4 : (byte)0xFF),
            RightBackground = Solid(0x24496B, translucent ? (byte)0xB8 : (byte)0xFF),
            Foreground = Solid(0x1E1E1E),
            SecondaryForeground = Solid(0x5A6672),
            Hover = Solid(0xCDE4F7),
            NewBackground = Solid(0xFFE3A6),
            Separator = Solid(0xD6E5F5),
            SearchBackground = Solid(0xFFFFFF),
            SearchBorder = Solid(0xA9BFD3),
            AccentBrush = Solid(accent),
            MenuBackground = Solid(0xFFFFFF),
            MenuBorder = Solid(0x979797),
            ScrollThumb = Solid(0x000000, 0x60),
            PowerBackground = Solid(0x000000, 0x14),
        };
    }

    /// <summary>Windows 95 to 2000: flat gray with a navy selection.</summary>
    private static MenuTheme Classic(string signature, MenuMetrics metrics)
    {
        var navy = Color.FromRgb(0x0A, 0x24, 0x6A);
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            SquareCorners = true,
            Accent = navy,
            LeftBackground = Solid(0xFFFFFF),
            RightBackground = Solid(0xD4D0C8),
            Foreground = Solid(0x000000),
            SecondaryForeground = Solid(0x505050),
            Hover = Solid(navy),
            HoverForeground = Solid(0xFFFFFF),
            NewBackground = Solid(0xFFE9A8),
            Separator = Solid(0x808080),
            SearchBackground = Solid(0xFFFFFF),
            SearchBorder = Solid(0x808080),
            AccentBrush = Solid(navy),
            MenuBackground = Solid(0xD4D0C8),
            MenuBorder = Solid(0x808080),
            ScrollThumb = Solid(0x808080),
            PowerBackground = Solid(0x000000, 0x14),
        };
    }

    private static MenuTheme Custom(string signature, MenuMetrics metrics, bool translucent, StartMenuSettings s)
    {
        var defaults = new StartMenuSettings();
        Color back = ParseColor(s.CustomBackgroundColor, defaults.CustomBackgroundColor);
        Color text = ParseColor(s.CustomTextColor, defaults.CustomTextColor);
        Color highlight = ParseColor(s.CustomHighlightColor, defaults.CustomHighlightColor);
        bool dark = IsDarkColor(back);
        byte a = BackgroundAlpha(translucent, dark);
        // Everything between text and background is a mix of the two, so any pair of colors fits together.
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            IsDark = dark,
            Translucent = translucent,
            Accent = highlight,
            LeftBackground = Solid(back, a),
            RightBackground = Solid(Mix(back, dark ? Colors.Black : text, dark ? 0.2 : 0.07), a),
            Foreground = Solid(text),
            SecondaryForeground = Solid(Mix(text, back, 0.35)),
            Hover = Solid(highlight),
            HoverForeground = Solid(IsDarkColor(highlight) ? Colors.White : Colors.Black),
            NewBackground = Solid(0xFFB900, 0x48),
            Separator = Solid(text, 0x38),
            SearchBackground = Solid(Mix(back, dark ? Colors.Black : Colors.White, 0.4)),
            SearchBorder = Solid(Mix(back, text, 0.3)),
            AccentBrush = Solid(highlight),
            MenuBackground = Solid(back),
            MenuBorder = Solid(Mix(back, text, 0.3)),
            ScrollThumb = Solid(text, 0x70),
            PowerBackground = Solid(text, 0x20),
        };
    }

    /// <summary>The user's Windows contrast theme, from the system colors.</summary>
    private static MenuTheme HighContrast(string signature, MenuMetrics metrics)
    {
        Color back = SystemColors.WindowColor, text = SystemColors.WindowTextColor;
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            IsDark = IsDarkColor(back),
            Accent = SystemColors.HighlightColor,
            LeftBackground = Solid(back),
            RightBackground = Solid(back),
            Foreground = Solid(text),
            SecondaryForeground = Solid(text),
            Hover = Solid(SystemColors.HighlightColor),
            HoverForeground = Solid(SystemColors.HighlightTextColor),
            Separator = Solid(text),
            SearchBackground = Solid(back),
            SearchBorder = Solid(text),
            AccentBrush = Solid(SystemColors.HighlightColor),
            MenuBackground = Solid(back),
            MenuBorder = Solid(text),
            ScrollThumb = Solid(text),
            PowerBackground = Solid(back),
        };
    }

    private Brush? _tooltipForeground;
    public Brush TooltipForeground { get => _tooltipForeground ?? Foreground; private set => _tooltipForeground = value; }

    // ---- Colors ----

    internal static Color ParseColor(string? text, string fallback)
    {
        foreach (var t in new[] { text, fallback })
            if (t is { Length: 7 } && t[0] == '#' && uint.TryParse(t.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                                                                System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
                return Rgb(rgb);
        return Colors.Gray;
    }

    internal static bool IsDarkColor(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 140;

    internal static Color Mix(Color a, Color b, double share)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    private static Color Rgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static Brush Solid(uint rgb, byte alpha = 0xFF) => Solid(Rgb(rgb), alpha);
    private static Brush Solid(Color c, byte alpha = 0xFF) => Freeze(new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)));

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
