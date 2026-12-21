using EzShell.StartMenu;
using static EzShell.StartMenu.Native;

namespace EzShell.Tests;

public class MenuPlacementTests
{
    private const int W = 430, H = 560;
    private static readonly RECT Screen = new(0, 0, 1920, 1080);

    private static (int, int) At(RECT work, RECT? bar, RECT? start, RECT? full = null, int w = W, int h = H)
    {
        var p = MenuPlacement.Compute(work, full ?? Screen, bar, start, w, h);
        return (p.X, p.Y);
    }

    [Fact]
    public void Bottom_taskbar_opens_above_the_start_button()
        => Assert.Equal((700, 1032 - H), At(new(0, 0, 1920, 1032), new(0, 1032, 1920, 1080), new(700, 1032, 748, 1080)));

    [Fact]
    public void Top_taskbar_opens_below_it()
        => Assert.Equal((0, 48), At(new(0, 48, 1920, 1080), new(0, 0, 1920, 48), new(0, 0, 48, 48)));

    [Fact]
    public void Left_taskbar_with_start_at_the_top_opens_beside_the_top()
        => Assert.Equal((48, 0), At(new(48, 0, 1920, 1080), new(0, 0, 48, 1080), new(0, 0, 48, 48)));

    [Fact]
    public void Right_taskbar_opens_to_its_left()
        => Assert.Equal((1872 - W, 0), At(new(0, 0, 1872, 1080), new(1872, 0, 1920, 1080), new(1872, 0, 1920, 48)));

    [Fact]
    public void Side_taskbar_with_start_at_the_bottom_opens_level_with_it()
        => Assert.Equal((48, 1080 - H), At(new(48, 0, 1920, 1080), new(0, 0, 48, 1080), new(0, 1032, 48, 1080)));

    [Fact]
    public void Side_taskbar_with_centred_start_stays_on_screen()
        => Assert.Equal((48, 500), At(new(48, 0, 1920, 1080), new(0, 0, 48, 1080), new(0, 500, 48, 548), h: 560));

    [Fact]
    public void Auto_hidden_side_taskbar_does_not_cover_the_menu()
        => Assert.Equal((48, 0), At(Screen, new(0, 0, 48, 1080), new(0, 0, 48, 48)));

    [Fact]
    public void Unknown_start_button_is_not_used_for_placement()
        => Assert.Equal((0, 1032 - H), At(new(0, 0, 1920, 1032), new(0, 1032, 1920, 1080), new RECT()));

    [Fact]
    public void Monitor_left_of_the_main_one_has_negative_coordinates()
        => Assert.Equal((-1920, 1032 - H), At(new(-1920, 0, 0, 1032), new(-1920, 1032, 0, 1080), new(-1920, 1032, -1872, 1080), new(-1920, 0, 0, 1080)));

    [Fact]
    public void Menu_never_leaves_the_right_edge()
        => Assert.Equal((1920 - W, 1032 - H), At(new(0, 0, 1920, 1032), new(0, 1032, 1920, 1080), new(1800, 1032, 1848, 1080)));
}
