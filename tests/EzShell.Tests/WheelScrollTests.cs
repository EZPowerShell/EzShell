using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>The menu's lists scroll as far as the mouse wheel was turned.</summary>
internal static class WheelScrollTests
{
    private static double Scroll(double from, int delta, int lines = 3) => WheelScroll.Target(from, delta, lines, viewport: 400, max: 1000);

    [Test]
    public static void The_distance_follows_the_wheel()
    {
        Check.Equal(148.0, Scroll(100, -120), "one notch down");
        Check.Equal(52.0, Scroll(100, 120), "one notch up");
        Check.Equal(580.0, Scroll(100, -1200), "ten notches in one event");
    }

    [Test]
    public static void Small_steps_add_up_to_a_notch()
    {
        double at = 100;
        for (int i = 0; i < 8; i++) at = Scroll(at, -15);
        Check.Equal(148.0, at);
    }

    [Test]
    public static void The_Windows_setting_counts()
    {
        Check.Equal(116.0, Scroll(100, -120, lines: 1), "one line");
        Check.Equal(260.0, Scroll(100, -120, lines: 10), "ten lines");
        Check.Equal(484.0, Scroll(100, -120, lines: -1), "one screen at a time");
    }

    [Test]
    public static void Stops_at_both_ends()
    {
        Check.Equal(1000.0, Scroll(990, -120));
        Check.Equal(0.0, Scroll(10, 120));
        Check.Equal(0.0, WheelScroll.Target(0, -120, 3, viewport: 400, max: 0), "nothing to scroll");
    }
}
