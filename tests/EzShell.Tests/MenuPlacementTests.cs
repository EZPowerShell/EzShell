using EzShell.StartMenu;
using static EzShell.StartMenu.Native;

namespace EzShell.Tests;

/// <summary>The menu opens at the Start button wherever the taskbar is.</summary>
internal static class MenuPlacementTests
{
    private const int W = 430, H = 560;
    private static readonly RECT Screen = Rect(0, 0, 1920, 1080);

    private static RECT Rect(int left, int top, int right, int bottom) => new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private static void Opens((int, int, int, int) expected, RECT work, RECT? bar, RECT? start, RECT? full = null, int w = W, int h = H) =>
        Check.Equal(expected, MenuPlacement.Place(work, full ?? Screen, bar, start, w, h));

    [Test]
    public static void Above_a_taskbar_at_the_bottom()
    {
        RECT work = Rect(0, 0, 1920, 1032), bar = Rect(0, 1032, 1920, 1080);
        Opens((700, 1032 - H, W, H), work, bar, Rect(700, 1032, 748, 1080));
        Opens((1920 - W, 1032 - H, W, H), work, bar, Rect(1800, 1032, 1848, 1080)); // never past the right edge
        Opens((0, 1032 - H, W, H), work, bar, null);
        Opens((0, 1032 - H, W, H), work, bar, new RECT()); // the Start button wasn't found
        Opens((0, 1032 - H, W, H), work, null, null);
    }

    [Test]
    public static void Below_a_taskbar_at_the_top() =>
        Opens((0, 48, W, H), Rect(0, 48, 1920, 1080), Rect(0, 0, 1920, 48), Rect(0, 0, 48, 48));

    [Test]
    public static void Beside_a_taskbar_on_the_left_or_right_level_with_Start()
    {
        RECT left = Rect(0, 0, 48, 1080), besideLeft = Rect(48, 0, 1920, 1080);
        Opens((48, 0, W, H), besideLeft, left, Rect(0, 0, 48, 48));
        Opens((48, 1080 - H, W, H), besideLeft, left, Rect(0, 1032, 48, 1080));
        Opens((48, 500, W, H), besideLeft, left, Rect(0, 500, 48, 548));
        Opens((48, 1080 - 700, W, 700), besideLeft, left, Rect(0, 500, 48, 548), h: 700); // stays on the screen
        Opens((1872 - W, 0, W, H), Rect(0, 0, 1872, 1080), Rect(1872, 0, 1920, 1080), Rect(1872, 0, 1920, 48));
    }

    [Test]
    public static void Never_over_a_taskbar_that_hides_itself()
    {
        Opens((48, 0, W, H), Screen, Rect(0, 0, 48, 1080), Rect(0, 0, 48, 48));
        Opens((0, 0, W, 1032), Screen, Rect(0, 1032, 1920, 1080), Rect(0, 1032, 48, 1080), h: 1200); // and no taller than the room
    }

    [Test]
    public static void On_a_monitor_left_of_the_main_one() =>
        Opens((-1920, 1032 - H, W, H), Rect(-1920, 0, 0, 1032), Rect(-1920, 1032, 0, 1080), Rect(-1920, 1032, -1872, 1080), Rect(-1920, 0, 0, 1080));
}
