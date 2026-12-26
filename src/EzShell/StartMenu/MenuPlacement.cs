using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>Where the menu goes, in physical pixels. No window calls, so every taskbar position can be tested.</summary>
internal static class MenuPlacement
{
    /// <summary>
    /// At the Start button, against the taskbar, never over it and never larger than the room there is (the columns
    /// scroll then).
    /// </summary>
    /// <param name="bar">The taskbar's window, null if this monitor has none. It matters beside the work area because an
    /// auto-hide taskbar takes nothing off that: a tall menu used to cover the Start button. It may be hidden or on its
    /// way in or out; the menu leaves room for where it will be, see <see cref="WhenShown"/>.</param>
    /// <param name="start">The Start button; null or empty when it wasn't found.</param>
    public static (int x, int y, int w, int h) Place(RECT work, RECT full, RECT? bar, RECT? start, int w, int h)
    {
        int left = work.Left, top = work.Top, right = work.Right, bottom = work.Bottom;
        int midX = full.Left + full.Width / 2, midY = full.Top + full.Height / 2;
        if (start is { IsEmpty: true }) start = null;
        bool barOnTop = false, barOnSide = false;
        RECT b = bar is RECT now ? WhenShown(now, full) : default;
        if (bar != null)
        {
            barOnSide = b.Height > b.Width;
            if (barOnSide)
            {
                if (b.Right <= midX) left = Math.Max(left, b.Right);
                else if (b.Left > midX) right = Math.Min(right, b.Left);
            }
            else if (b.Bottom <= midY)
            {
                barOnTop = true;
                top = Math.Max(top, b.Bottom);
            }
            else if (b.Top > midY) bottom = Math.Min(bottom, b.Top);
        }
        w = Math.Min(w, right - left);
        h = Math.Min(h, bottom - top);
        if (!barOnSide) return (Clamp(start?.Left ?? left, left, right - w), barOnTop ? top : bottom - h, w, h);

        // A taskbar on the left or right edge: next to it, level with the Start button.
        int x = b.Left > midX ? right - w : left;
        int y = start is not RECT s ? top : s.Top + s.Height / 2 > midY ? s.Bottom - h : s.Top;
        return (x, Clamp(y, top, bottom - h), w, h);
    }

    /// <summary>
    /// Where the taskbar is once it has slid in. A hidden auto-hide taskbar lies past the edge of the screen but for
    /// about two pixels, and slides in over the menu as soon as the pointer touches that edge.
    /// </summary>
    private static RECT WhenShown(RECT b, RECT full)
    {
        int dx = 0, dy = 0;
        if (b.Height > b.Width) dx = Inwards(b.Left, b.Right, full.Left, full.Right);
        else dy = Inwards(b.Top, b.Bottom, full.Top, full.Bottom);
        return new RECT(b.Left + dx, b.Top + dy, b.Right + dx, b.Bottom + dy);
    }

    private static int Inwards(int from, int to, int min, int max) => to > max ? max - to : from < min ? min - from : 0;

    private static int Clamp(int v, int min, int max) => Math.Max(min, Math.Min(v, max));
}
