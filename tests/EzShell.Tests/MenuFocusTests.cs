using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>How long the menu tries to get the focus, and when it leaves it to another window.</summary>
internal static class MenuFocusTests
{
    [Test]
    public static void Typing_does_not_stop_the_menu_from_taking_the_focus()
    {
        Check.True(!MenuFocus.UserWentElsewhere(switchKey: false, otherWindow: false, wasFlyout: false, input: true), "typed into the window in front");
        Check.True(!MenuFocus.UserWentElsewhere(switchKey: false, otherWindow: true, wasFlyout: true, input: true), "Windows' Search closed while typing");
        Check.True(!MenuFocus.UserWentElsewhere(switchKey: false, otherWindow: true, wasFlyout: false, input: false), "Windows moved the focus by itself");
    }

    [Test]
    public static void The_menu_leaves_the_focus_where_the_user_went()
    {
        Check.True(MenuFocus.UserWentElsewhere(switchKey: true, otherWindow: false, wasFlyout: false, input: true), "clicked the window in front");
        Check.True(MenuFocus.UserWentElsewhere(switchKey: true, otherWindow: true, wasFlyout: true, input: true), "Alt+Tab away from Windows' Search");
        Check.True(MenuFocus.UserWentElsewhere(switchKey: false, otherWindow: true, wasFlyout: false, input: true), "tapped another window on a touch screen");
    }

    [Test]
    public static void The_menu_stops_trying_within_three_seconds()
    {
        Check.True(MenuFocus.LookAfterMs.Sum() < 3000, "stops soon");
        Check.True(MenuFocus.LooksWithFocus < MenuFocus.LookAfterMs.Length, "a menu without the focus gets more tries");
    }
}
