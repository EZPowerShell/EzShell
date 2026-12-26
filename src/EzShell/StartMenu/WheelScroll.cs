using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EzShell.StartMenu;

/// <summary>
/// Mouse wheel scrolling as far as the wheel was turned. WPF's own scrolls one step per event, however large or small
/// the movement was, so a fast wheel crawls and a high-resolution one or a touchpad races.
/// </summary>
internal static class WheelScroll
{
    private const double LineHeight = 16; // so the usual three lines are 48, the step WPF takes
    private const int WheelDelta = 120;   // one notch

    public static void Attach(ScrollViewer viewer)
    {
        double target = 0;
        long lastTick = long.MinValue / 2;
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (e.Handled || e.Delta == 0 || Mouse.Captured != null) return; // captured: the scroll bar is being dragged
            e.Handled = true;
            // Scrolling takes effect at the next layout pass: an event that arrives before it goes on from the place already
            // asked for instead of the old one.
            long now = Environment.TickCount64;
            double from = now - lastTick < 250 ? target : viewer.VerticalOffset;
            target = Target(from, e.Delta, SystemParameters.WheelScrollLines, viewer.ViewportHeight, viewer.ScrollableHeight);
            lastTick = now;
            viewer.ScrollToVerticalOffset(target);
        };
    }

    /// <summary>The offset to scroll to.</summary>
    /// <param name="delta">120 per notch, positive away from the user. Can be any part or multiple of that.</param>
    /// <param name="lines">Windows' "Lines to scroll at a time"; -1 is "One screen at a time".</param>
    public static double Target(double from, int delta, int lines, double viewport, double max)
    {
        // Of a screen, one line stays in view to find the place again.
        double perNotch = lines < 0 ? Math.Max(LineHeight, viewport - LineHeight) : Math.Max(1, lines) * LineHeight;
        return Math.Clamp(from - (double)delta / WheelDelta * perNotch, 0, Math.Max(0, max));
    }
}
