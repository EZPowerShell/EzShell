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
    public static void Leaves_room_for_a_hidden_taskbar_on_every_edge()
    {
        // Two pixels of a hidden taskbar stay on the screen.
        RECT start = Rect(700, 1078, 748, 1126);
        Opens((700, 1032 - H, W, H), Screen, Rect(0, 1078, 1920, 1126), start);
        Opens((700, 0, W, 1032), Screen, Rect(0, 1078, 1920, 1126), start, h: 1200);
        Opens((700, 48, W, H), Screen, Rect(0, -46, 1920, 2), Rect(700, -46, 748, 2));
        Opens((48, 0, W, H), Screen, Rect(-46, 0, 2, 1080), Rect(-46, 0, 2, 48));
        Opens((48, 1080 - H, W, H), Screen, Rect(-46, 0, 2, 1080), Rect(-46, 1032, 2, 1080)); // still level with Start
        Opens((1872 - W, 0, W, H), Screen, Rect(1918, 0, 1966, 1080), Rect(1918, 0, 1966, 48));
    }

    [Test]
    public static void Opens_in_the_same_place_while_the_taskbar_slides()
    {
        for (int top = 1032; top <= 1080; top += 8)
            Opens((700, 1032 - H, W, H), Screen, Rect(0, top, 1920, top + 48), Rect(700, top, 748, top + 48));
    }

    [Test]
    public static void Leaves_room_for_a_hidden_taskbar_on_another_monitor()
    {
        RECT above = Rect(-300, -1440, 2260, 0); // its bottom edge is the main screen's top edge
        Opens((900, -48 - H, W, H), above, Rect(-300, -2, 2260, 46), Rect(900, -2, 948, 46), above);
        RECT left = Rect(-1920, 200, 0, 1280);
        Opens((-1872, 200, W, H), left, Rect(-1966, 200, -1918, 1280), Rect(-1966, 200, -1918, 248), left);
        Opens((-48 - W, 200, W, H), left, Rect(-2, 200, 46, 1280), Rect(-2, 200, 46, 248), left);
    }

    [Test]
    public static void On_a_monitor_left_of_the_main_one() =>
        Opens((-1920, 1032 - H, W, H), Rect(-1920, 0, 0, 1032), Rect(-1920, 1032, 0, 1080), Rect(-1920, 1032, -1872, 1080), Rect(-1920, 0, 0, 1080));
}
