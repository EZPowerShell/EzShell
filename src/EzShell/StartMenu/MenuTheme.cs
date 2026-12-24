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
    /// <summary>One of Windows' contrast themes is on: colours come from there instead of from the settings.</summary>
    public bool HighContrast { get; private init; }
    /// <summary>Square window corners (classic gray).</summary>
    public bool SquareCorners { get; private init; }
    public Color Accent { get; private init; }

    private MenuTheme? _right;
    /// <summary>Colours of the right column, which some skins paint differently (white text on glass).</summary>
    public MenuTheme Right { get => _right ?? this; private init => _right = value; }

    public Brush LeftBackground { get; private init; } = Brushes.White;
    public Brush RightBackground { get; private init; } = Brushes.White;
    public Brush Foreground { get; private init; } = Brushes.Black;
    public Brush SecondaryForeground { get; private init; } = Brushes.Gray;
    public Brush Hover { get; private init; } = Brushes.LightGray;
    /// <summary>Line around the highlighted row: the highlight alone is hard to tell from the background.</summary>
    public Brush HoverOutline { get; private init; } = Brushes.Gray;
    /// <summary>Text on the highlighted row; null = it keeps its own colour, which is readable there too.</summary>
    public Brush? HoverForeground { get; private init; }
    /// <summary>Text of rows that can't be used.</summary>
    public Brush DisabledForeground { get; private init; } = Brushes.Gray;
    /// <summary>Behind newly installed programs; null = no colour (contrast themes), bold text instead.</summary>
    public Brush? NewBackground { get; private init; }
    public Brush Separator { get; private init; } = Brushes.LightGray;
    public Brush SearchBackground { get; private init; } = Brushes.White;
    public Brush SearchBorder { get; private init; } = Brushes.Gray;
    public Brush AccentBrush { get; private init; } = Brushes.DodgerBlue;
    public Brush MenuBackground { get; private init; } = Brushes.White;
    private Brush? _menuForeground;
    /// <summary>Text on <see cref="MenuBackground"/> (submenus and tooltips).</summary>
    public Brush MenuForeground { get => _menuForeground ?? Foreground; private init => _menuForeground = value; }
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
        $"{dark}|{translucent}|{accent}|{s.UseAccentColor}|{s.Size}|{s.Skin}"
        + (s.Skin == MenuSkin.Custom ? $"|{s.CustomBackgroundColor}|{s.CustomTextColor}|{s.CustomHighlightColor}" : "");

    /// <summary>
    /// The signature the theme would have now (a few registry reads, no brushes): lets the menu reuse its
    /// theme and UI on every open and rebuild only when Windows' theme or accent color changed.
    /// </summary>
    public static string CurrentSignature(StartMenuSettings s, bool translucent)
    {
        if (SystemParameters.HighContrast) return ContrastSignature(s);
        var (dark, accent) = ReadInputs(s);
        return MakeSignature(s, translucent, dark, accent);
    }

    private static string ContrastSignature(StartMenuSettings s) =>
        $"contrast|{SystemColors.WindowColor}|{SystemColors.WindowTextColor}|{SystemColors.HighlightColor}"
        + $"|{SystemColors.HighlightTextColor}|{SystemColors.GrayTextColor}|{s.Size}";

    /// <summary>
    /// Windows' contrast themes: only the colours the user chose there, in the pairs meant for each other, solid,
    /// and with lines where the normal themes use shades.
    /// </summary>
    private static MenuTheme CreateContrast(StartMenuSettings s)
    {
        var back = Freeze(new SolidColorBrush(SystemColors.WindowColor));
        var text = Freeze(new SolidColorBrush(SystemColors.WindowTextColor));
        var highlight = Freeze(new SolidColorBrush(SystemColors.HighlightColor));
        return new MenuTheme
        {
            _signature = ContrastSignature(s),
            Metrics = MenuMetrics.For(s.Size),
            IsDark = Contrast(SystemColors.WindowColor, Colors.White) > Contrast(SystemColors.WindowColor, Colors.Black),
            Translucent = false,
            HighContrast = true,
            Accent = SystemColors.HighlightColor,
            LeftBackground = back,
            RightBackground = back,
            Foreground = text,
            SecondaryForeground = text,
            Hover = highlight,
            HoverOutline = highlight,
            HoverForeground = Freeze(new SolidColorBrush(SystemColors.HighlightTextColor)),
            DisabledForeground = Freeze(new SolidColorBrush(SystemColors.GrayTextColor)),
            Separator = text,
            SearchBackground = back,
            SearchBorder = text,
            AccentBrush = highlight,
            MenuBackground = back,
            MenuBorder = text,
            ScrollThumb = text,
            PowerBackground = back,
        };
    }

    /// <summary>WCAG contrast ratio, 1 (same) to 21 (black on white). Ignores transparency.</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double L(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        double la = L(a), lb = L(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// <paramref name="color"/>, made lighter (dark theme) or darker until it stands out from every background by
    /// 3:1, the least that counts as visible for lines and shapes.
    /// </summary>
    public static Color VisibleOn(Color color, bool dark, params Color[] backgrounds)
    {
        byte end = dark ? (byte)255 : (byte)0;
        for (int i = 0; i < 20 && backgrounds.Any(b => Contrast(color, b) < 3); i++)
        {
            byte Step(byte v) => (byte)Math.Round(v + (end - v) * 0.1);
            color = Color.FromRgb(Step(color.R), Step(color.G), Step(color.B));
        }
        return color;
    }

    /// <summary>Contrast themes and the classic gray are always solid.</summary>
    public static bool AllowsTranslucency(StartMenuSettings s) => !SystemParameters.HighContrast && s.Skin != MenuSkin.Classic;

    public static MenuTheme Create(StartMenuSettings s, bool translucent)
    {
        if (SystemParameters.HighContrast) return CreateContrast(s); // the user's contrast theme always wins
        var (dark, accent) = ReadInputs(s);
        return Create(s, translucent, dark, accent);
    }

    internal static MenuTheme Create(StartMenuSettings s, bool translucent, bool dark, Color accent)
    {
        string signature = MakeSignature(s, translucent, dark, accent);
        var metrics = MenuMetrics.For(s.Size);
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
        Color left = Rgb(dark ? 0x2B2B2Bu : 0xFAFAFAu), right = Rgb(dark ? 0x1E1E1Eu : 0xE9EBEEu);
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            IsDark = dark,
            Translucent = translucent,
            Accent = accent,
            LeftBackground = Solid(left, a),
            RightBackground = Solid(right, a),
            Foreground = dark ? Solid(0xF2F2F2) : Solid(0x1A1A1A),
            SecondaryForeground = dark ? Solid(0xA8A8A8) : Solid(0x5F5F5F),
            Hover = useAccent ? Solid(accent, dark ? (byte)0x66 : (byte)0x40) : dark ? Solid(0xFFFFFF, 0x30) : Solid(0x000000, 0x1C),
            HoverOutline = Solid(VisibleOn(accent, dark, left, right)),
            DisabledForeground = dark ? Solid(0xA8A8A8) : Solid(0x5F5F5F),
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
        Color accent = Rgb(0x3C7FB1), glass = Rgb(0x24496B);
        var right = new MenuTheme
        {
            Metrics = metrics,
            IsDark = true,
            Accent = accent,
            Foreground = Solid(0xFFFFFF),
            SecondaryForeground = Solid(0xD5E3F0),
            Hover = Solid(0xFFFFFF, 0x30),
            HoverOutline = Solid(0xBFD8EE),
            DisabledForeground = Solid(0xB4C8DA),
            Separator = Solid(0xFFFFFF, 0x40),
            MenuBackground = Solid(0xFFFFFF),
            MenuForeground = Solid(0x1E1E1E),
            MenuBorder = Solid(0x979797),
            PowerBackground = Solid(0xFFFFFF, 0x20),
        };
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            Translucent = translucent,
            Accent = accent,
            Right = right,
            LeftBackground = Solid(0xFFFFFF, translucent ? (byte)0xF4 : (byte)0xFF),
            RightBackground = Solid(glass, translucent ? (byte)0xC8 : (byte)0xFF),
            Foreground = Solid(0x1E1E1E),
            SecondaryForeground = Solid(0x5A6672),
            Hover = Solid(0xCDE4F7),
            HoverOutline = Solid(accent),
            DisabledForeground = Solid(0x5A6672),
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
        var navy = Rgb(0x0A246A);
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
            HoverOutline = Solid(navy),
            HoverForeground = Solid(0xFFFFFF),
            DisabledForeground = Solid(0x505050),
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

    /// <summary>Everything between the user's text and background colour is a mix of the two, so any pair fits together.</summary>
    private static MenuTheme Custom(string signature, MenuMetrics metrics, bool translucent, StartMenuSettings s)
    {
        var defaults = new StartMenuSettings();
        Color back = ParseColor(s.CustomBackgroundColor, defaults.CustomBackgroundColor);
        Color text = ParseColor(s.CustomTextColor, defaults.CustomTextColor);
        Color highlight = ParseColor(s.CustomHighlightColor, defaults.CustomHighlightColor);
        bool dark = Contrast(back, Colors.White) > Contrast(back, Colors.Black);
        byte a = BackgroundAlpha(translucent, dark);
        Color right = Mix(back, dark ? Colors.Black : text, dark ? 0.2 : 0.07);
        Brush faint = Solid(Fainter(text, back, right));
        return new MenuTheme
        {
            _signature = signature,
            Metrics = metrics,
            IsDark = dark,
            Translucent = translucent,
            Accent = highlight,
            LeftBackground = Solid(back, a),
            RightBackground = Solid(right, a),
            Foreground = Solid(text),
            SecondaryForeground = faint,
            Hover = Solid(highlight),
            HoverOutline = Solid(VisibleOn(highlight, dark, back, right)),
            HoverForeground = Solid(Contrast(highlight, Colors.White) >= Contrast(highlight, Colors.Black) ? Colors.White : Colors.Black),
            DisabledForeground = faint,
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

    // ---- Colours ----

    /// <summary>"#RRGGBB" (the # can be missing); anything else gives the fallback.</summary>
    internal static Color ParseColor(string? text, string fallback) =>
        Rgb(uint.Parse((StartMenuSettings.IsValidColor(text) ? text! : fallback).Trim().TrimStart('#'),
            System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));

    private static Color Mix(Color a, Color b, double share)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    /// <summary>The text colour moved towards the background, but only as far as it stays easy to read (4.5:1).</summary>
    private static Color Fainter(Color text, params Color[] backgrounds)
    {
        for (double share = 0.35; share > 0; share -= 0.05)
            if (Mix(text, backgrounds[0], share) is var c && backgrounds.All(b => Contrast(c, b) >= 4.5)) return c;
        return text;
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
