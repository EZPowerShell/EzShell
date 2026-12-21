using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>Where the menu goes, in physical pixels. No window calls, so every taskbar position can be tested.</summary>
internal static class MenuPlacement
{
    /// <param name="work">Work area of the monitor.</param>
    /// <param name="full">Whole monitor.</param>
    /// <param name="bar">The taskbar on this monitor, or null when it has none.</param>
    /// <param name="start">The Start button, or null (or empty) when it could not be found.</param>
    public static POINT Compute(RECT work, RECT full, RECT? bar, RECT? start, int w, int h)
    {
        var button = start is RECT s && s.Width > 0 && s.Height > 0 ? start : null;
        if (bar is RECT side && side.Height > side.Width) return BesideTaskbar(work, side, full, button, w, h);

        int middle = full.Top + full.Height / 2;
        int x = Clamp(button?.Left ?? work.Left, work.Left, work.Right - w);
        int y;
        if (bar is RECT top && top.Bottom <= middle)
        {
            // An auto-hide taskbar does not shrink the work area: start below the shown bar.
            y = Math.Max(work.Top, Math.Min(top.Bottom, middle));
        }
        else
        {
            int bottom = work.Bottom;
            if (bar is RECT low && low.Top > middle) bottom = Math.Min(bottom, low.Top);
            y = bottom - h;
        }
        return new POINT(x, Math.Max(full.Top, y));
    }

    /// <summary>Taskbar on the left or right edge: the menu opens next to it, level with the Start button.</summary>
    private static POINT BesideTaskbar(RECT work, RECT bar, RECT full, RECT? button, int w, int h)
    {
        bool onLeft = bar.Left + bar.Width / 2 < full.Left + full.Width / 2;
        int x = onLeft ? Math.Max(work.Left, bar.Right) : Math.Min(work.Right, bar.Left) - w;
        int y = work.Top;
        if (button is RECT b)
        {
            bool lowerHalf = b.Top + b.Height / 2 > full.Top + full.Height / 2;
            y = lowerHalf ? b.Bottom - h : b.Top;
        }
        return new POINT(Clamp(x, full.Left, full.Right - w), Clamp(y, work.Top, work.Bottom - h));
    }

    /// <summary>Like Math.Clamp, but a menu larger than the space keeps its top-left corner visible.</summary>
    private static int Clamp(int v, int min, int max) => Math.Max(min, Math.Min(v, max));
}
