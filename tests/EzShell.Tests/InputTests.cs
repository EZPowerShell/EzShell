using EzShell.StartMenu;
using KeyEvent = EzShell.StartMenu.Native.KBDLLHOOKSTRUCT;

namespace EzShell.Tests;

/// <summary>The decisions of the keyboard and mouse hooks. The hooks themselves are used in tests/windows.ps1.</summary>
public static class InputTests
{
    [Test]
    public static void Virtual_machine_and_remote_programs_keep_the_Win_key()
    {
        foreach (var path in new[] { @"C:\Windows\System32\vmconnect.exe", @"C:\Program Files\Oracle\VirtualBox\VirtualBoxVM.exe", "parsecd.exe" })
            Check.Equal(true, InputHooks.IsGuestProgram(path), path);
        foreach (var path in new[] { null, "", @"C:\Program Files\Oracle\VirtualBox\VirtualBox.exe", @"C:\vmconnect.exe\notepad.exe" })
            Check.Equal(false, InputHooks.IsGuestProgram(path), path ?? "unknown");
    }

    [Test]
    public static void After_Win_plus_key_Windows_knows_whether_Win_is_still_down()
    {
        Check.Equal(false, InputHooks.WinUpWasLost(comboInjected: true, winDownInWindows: true, silentMs: 60_000, silenceLimitMs: 650));
        Check.Equal(true, InputHooks.WinUpWasLost(comboInjected: true, winDownInWindows: false, silentMs: 0, silenceLimitMs: 650));
    }

    [Test]
    public static void A_Win_key_held_alone_counts_as_released_after_its_silence_limit()
    {
        Check.Equal(false, InputHooks.WinUpWasLost(comboInjected: false, winDownInWindows: false, silentMs: 650, silenceLimitMs: 650));
        Check.Equal(true, InputHooks.WinUpWasLost(comboInjected: false, winDownInWindows: false, silentMs: 651, silenceLimitMs: 650));
    }

    [Test]
    public static void The_silence_limit_follows_the_keyboard()
    {
        Check.Equal(1500L, InputHooks.WinSilenceLimit(keyboardDelay: 0, keysMayNotRepeat: false, winRepeats: false), "repeat not seen yet");
        Check.Equal(650L, InputHooks.WinSilenceLimit(keyboardDelay: 0, keysMayNotRepeat: false, winRepeats: true), "shortest delay");
        Check.Equal(1400L, InputHooks.WinSilenceLimit(keyboardDelay: 3, keysMayNotRepeat: false, winRepeats: true), "longest delay");
        Check.Equal(1400L, InputHooks.WinSilenceLimit(keyboardDelay: 99, keysMayNotRepeat: false, winRepeats: true), "nonsense from Windows");
        Check.Equal(8000L, InputHooks.WinSilenceLimit(keyboardDelay: 0, keysMayNotRepeat: true, winRepeats: true), "Filter Keys");
    }

    [Test]
    public static void A_pixel_survives_the_way_through_SendInput()
    {
        // One monitor, a second one on the left, three, an odd width, 8K, a portrait one above.
        foreach (var (origin, size) in new[] { (0, 1920), (-1920, 3840), (-2560, 6400), (0, 1366), (0, 7680), (-1080, 4520) })
            for (int pixel = origin; pixel < origin + size; pixel++)
            {
                int absolute = InputHooks.ToAbsolute(pixel, origin, size);
                Check.True(absolute is >= 0 and <= 65535, $"{pixel} of {origin}+{size}: {absolute} is out of range");
                Check.Equal(pixel, (int)((long)absolute * size >> 16) + origin, $"{origin}+{size}"); // as Windows converts it back
            }
        Check.Equal(0, InputHooks.ToAbsolute(5, 0, 0), "no screen size");
    }

    private const uint Shift = 0xA0, Ctrl = 0xA2;
    private static KeyEvent Down(uint key) => new() { vkCode = key };
    private static KeyEvent Up(uint key) => new() { vkCode = key, flags = Native.LLKHF_UP };

    [Test]
    public static void Held_keys_without_a_release_are_found_last_one_first()
    {
        Check.List([], StillDown(), "nothing held");
        Check.List([], StillDown(Down(Shift), Down('N'), Up('N'), Up(Shift)), "all released");
        Check.List([Shift], StillDown(Down(Shift), Down('N'), Up('N')), "Shift still down");
        Check.List(['V', Ctrl], StillDown(Down(Ctrl), Down('V')), "both still down");
        Check.List(['A'], StillDown(Down('A'), Down('A'), Down('A')), "auto-repeat is one key");
        Check.List(['A'], StillDown(Down('A'), Up('A'), Down('A')), "pressed again");

        static IEnumerable<uint> StillDown(params KeyEvent[] keys) => InputHooks.StillDown([.. keys]).Select(k => k.vkCode);
    }

    [Test]
    public static void Only_Shift_Ctrl_and_Alt_are_modifiers()
    {
        foreach (uint key in new uint[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 })
            Check.True(InputHooks.IsModifier(Down(key)), $"0x{key:X}");
        foreach (uint key in new uint[] { 'A', 0x0D, 0x0F, 0x13, 0x14, 0x5B, 0x9F, 0xA6 })
            Check.True(!InputHooks.IsModifier(Down(key)), $"0x{key:X}");
    }
}
