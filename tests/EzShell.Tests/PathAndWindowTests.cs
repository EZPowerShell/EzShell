using EzShell.Settings;
using EzShell.StartMenu;

namespace EzShell.Tests;

public static class PathAndWindowTests
{
    // C: is a local disk, N: a mapped server, U: an unplugged drive, anything else can't be asked.
    private static DriveType Drive(string root) => root[0] switch
    {
        'C' => DriveType.Fixed, 'N' => DriveType.Network, 'U' => DriveType.NoRootDirectory, _ => DriveType.Unknown,
    };

    [Test]
    public static void Only_places_that_can_be_slow_are_opened_away_from_the_menu()
    {
        foreach (var (path, slow) in new[]
                 {
                     (@"C:\gone", false), (@"N:\x", true), ("N:/x", true), (@"\\srv\s", true), (@"\\?\C:\x", true),
                     (@"Z:\x", true), (@"U:\x", false), ("relative", false), ("C:", false), ("N:", true), ("N:x", false),
                 })
            Check.Equal(slow, PathCheck.MayBlock(path, Drive), path);
    }

    [Test]
    public static void Only_what_is_certainly_gone_counts_as_missing()
    {
        foreach (var (path, missing) in new[]
                 {
                     (@"C:\gone", true), (@"C:\here", false), (@"N:\gone", false), (@"\\srv\gone", false),
                     (@"U:\gone", false), ("relative", true), ("N:", false), ("U:", false),
                 })
            Check.Equal(missing, PathCheck.IsMissing(path, Drive, p => p.EndsWith("here")), path);
    }

    private static readonly (int, int, int, int) Screen = (0, 0, 1920, 1040);

    [Test]
    public static void A_settings_window_that_fits_is_not_touched() =>
        Check.Equal((100, 50, 1100, 850), SettingsWindowState.Fit((100, 50, 1100, 850), Screen));

    [Test]
    public static void A_settings_window_off_the_screen_is_moved_onto_it_at_the_same_size()
    {
        Check.Equal((920, 240, 1920, 1040), SettingsWindowState.Fit((1500, 600, 2500, 1400), Screen));
        Check.Equal((0, 0, 1000, 800), SettingsWindowState.Fit((-300, -40, 700, 760), Screen));
        // A monitor left of the main one.
        Check.Equal((-1280, 0, -280, 700), SettingsWindowState.Fit((-1500, -100, -500, 600), (-1280, 0, 0, 984)));
    }

    [Test]
    public static void A_settings_window_larger_than_the_screen_is_made_to_fit() =>
        Check.Equal((0, 0, 1280, 680), SettingsWindowState.Fit((200, 100, 1600, 1000), (0, 0, 1280, 680)));
}
