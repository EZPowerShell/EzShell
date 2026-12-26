namespace EzShell.StartMenu;

/// <summary>When the menu looks whether it has the focus, and when it stops asking for it. No window calls, so it can be tested.</summary>
internal static class MenuFocus
{
    /// <summary>
    /// Waits in milliseconds between the looks after the menu opened, about two and a half seconds in all. Explorer can be
    /// that busy right after sign-in, and until then what is typed goes to another window.
    /// </summary>
    public static readonly int[] LookAfterMs = { 1, 100, 250, 250, 500, 500, 750 };

    /// <summary>A menu that has the focus is looked at this many times. The other looks are for one that never got it.</summary>
    public const int LooksWithFocus = 3;

    /// <summary>
    /// The user went to another window while the menu was trying to get the focus: it must not be taken from there.
    /// Typing alone says nothing. It was most likely meant for the menu.
    /// </summary>
    /// <param name="switchKey">A mouse button, Tab (as in Alt+Tab) or Enter was pressed since the menu opened.</param>
    /// <param name="otherWindow">Another window is in front than at the last try.</param>
    /// <param name="wasFlyout">At the last try that was Windows' Search or Start, which the menu itself closes; then
    /// another window comes to the front without the user.</param>
    /// <param name="input">There was input of any kind since the last try.</param>
    public static bool UserWentElsewhere(bool switchKey, bool otherWindow, bool wasFlyout, bool input) =>
        switchKey || (otherWindow && !wasFlyout && input);
}
