using System.Windows.Media;
using EzShell.Core;
using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>Every set of menu colours must be readable. WPF's colours exist on Windows only.</summary>
internal static class MenuThemeTests
{
    /// <summary>The checks have methods of their own: one that mentions WPF's colours can't even start elsewhere.</summary>
    private static void OnWindows(Action check)
    {
        if (!OperatingSystem.IsWindows()) throw new SkipException("needs WPF");
        check();
    }

    [Test]
    public static void Every_color_choice_is_readable() => OnWindows(CheckEveryChoice);

    [Test]
    public static void Own_colors_that_go_together_stay_readable_everywhere() => OnWindows(CheckOwnColors);

    private static Color Of(Brush b) => ((SolidColorBrush)b).Color;

    /// <summary>What is seen when a colour with some transparency lies on another.</summary>
    private static Color Over(Color top, Color under)
    {
        static byte M(byte t, byte u, byte alpha) => (byte)Math.Round(u + (t - u) * alpha / 255.0);
        return Color.FromRgb(M(top.R, under.R, top.A), M(top.G, under.G, top.A), M(top.B, under.B, top.A));
    }

    private static void AtLeast(double ratio, Color c, Color on, string what) =>
        Check.True(MenuTheme.Contrast(c, on) >= ratio, $"{what}: {c} on {on} is only {MenuTheme.Contrast(c, on):0.0}:1");

    private static void Readable(MenuTheme t, Color back, string what)
    {
        AtLeast(4.5, Of(t.Foreground), back, what + ", text");
        AtLeast(4.5, Of(t.SecondaryForeground), back, what + ", small text");
        AtLeast(3, Of(t.HoverOutline), back, what + ", outline of the highlighted row");
        AtLeast(4.5, Of(t.HoverForeground ?? t.Foreground), Over(Of(t.Hover), back), what + ", text of the highlighted row");
        AtLeast(4.5, Of(t.Foreground), Over(Of(t.PowerBackground), back), what + ", power button");
        if (t.NewBackground is { } marked) AtLeast(4.5, Of(t.Foreground), Over(Of(marked), back), what + ", new program");
        AtLeast(4.5, Of(t.MenuForeground), Of(t.MenuBackground), what + ", submenu");
        AtLeast(4.5, Of(t.HoverForeground ?? t.MenuForeground), Over(Of(t.Hover), Of(t.MenuBackground)), what + ", highlighted row of a submenu");
    }

    private static void CheckEveryChoice()
    {
        foreach (var skin in Enum.GetValues<MenuSkin>())
            foreach (bool dark in new[] { false, true })
                foreach (uint accent in new uint[] { 0x0078D4, 0xFFB900, 0xE81123, 0x4C4A48 })
                {
                    var s = new StartMenuSettings { Skin = skin };
                    var color = Color.FromRgb((byte)(accent >> 16), (byte)(accent >> 8), (byte)accent);
                    var t = MenuTheme.Create(s, translucent: false, dark, color);
                    string what = $"{skin} {(dark ? "dark" : "light")} {color}";
                    Readable(t, Of(t.LeftBackground), what);
                    // Submenus always use the left column's colours.
                    if (t.Right == t) Readable(t, Of(t.RightBackground), what + " right");
                    else Check.True(MenuTheme.Contrast(Of(t.Right.Foreground), Of(t.RightBackground)) >= 4.5
                                    && MenuTheme.Contrast(Of(t.Right.Foreground), Over(Of(t.Right.Hover), Of(t.RightBackground))) >= 4.5
                                    && MenuTheme.Contrast(Of(t.Right.HoverOutline), Of(t.RightBackground)) >= 3, what + " right");
                }
    }

    private static void CheckOwnColors()
    {
        foreach (var (back, text, highlight) in new[]
                 {
                     ("#FFFFFF", "#000000", "#FFFF00"), ("#000000", "#FFFFFF", "#000000"), ("#FFFFFF", "#6A6A6A", "#FFFFFF"),
                     ("fdf6e3", "073642", "268bd2"),
                 })
        {
            var s = new StartMenuSettings { Skin = MenuSkin.Custom, CustomBackgroundColor = back, CustomTextColor = text, CustomHighlightColor = highlight };
            var t = MenuTheme.Create(s, translucent: false, dark: false, Colors.Red);
            string what = $"{text} on {back}";
            Check.True(MenuTheme.Contrast(Of(t.SecondaryForeground), Of(t.LeftBackground)) >= 4.5, what + ", small text");
            Check.True(MenuTheme.Contrast(Of(t.HoverForeground!), Of(t.Hover)) >= 4.5, what + ", highlighted row");
            Check.True(MenuTheme.Contrast(Of(t.HoverOutline), Of(t.LeftBackground)) >= 3, what + ", outline");
        }
    }
}
