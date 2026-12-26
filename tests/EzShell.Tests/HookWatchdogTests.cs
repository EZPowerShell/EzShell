using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>When the watchdog takes the keyboard hook for removed by Windows. The hooks themselves are used in tests/windows.ps1.</summary>
public static class HookWatchdogTests
{
    private const long Never = long.MaxValue / 2; // how long ago, for something that hasn't happened

    [Test]
    public static void A_Win_press_the_hook_never_saw_means_the_hook_is_gone()
    {
        Check.Equal(true, InputHooks.MissedWin(pressed: true, sinceSeenMs: 60_000, sinceBlindMs: Never));
        Check.Equal(false, InputHooks.MissedWin(pressed: false, sinceSeenMs: 60_000, sinceBlindMs: Never), "no press");
        Check.Equal(false, InputHooks.MissedWin(pressed: true, sinceSeenMs: 3_000, sinceBlindMs: Never), "the hook saw it");
    }

    [Test]
    public static void A_Win_press_in_an_elevated_window_is_not_a_missed_one()
    {
        Check.Equal(false, InputHooks.MissedWin(pressed: true, sinceSeenMs: 60_000, sinceBlindMs: 0), "the elevated window has the focus");
        // Win opened Windows' Start menu, which has the focus now; the elevated window had it one watchdog round ago.
        Check.Equal(false, InputHooks.MissedWin(pressed: true, sinceSeenMs: 60_000, sinceBlindMs: 5_000), "it had the focus a moment ago");
        Check.Equal(true, InputHooks.MissedWin(pressed: true, sinceSeenMs: 60_000, sinceBlindMs: 60_000), "long ago");
    }
}
