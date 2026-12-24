using System.Text.Json;
using System.Text.Json.Nodes;
using EzShell.Core;

namespace EzShell.Tests;

public static class SettingsImportTests
{
    private static string Export(Action<AppSettings>? change = null)
    {
        var s = new AppSettings();
        change?.Invoke(s);
        return JsonSerializer.Serialize(s, AppSettings.JsonOptions);
    }

    [Test]
    public static void Unrelated_files_are_refused()
    {
        foreach (var text in new[]
                 {
                     "nonsense", "", "null", "[]", "{}", "{\"name\":\"x\",\"version\":\"1.0.0\"}", "{\"General\":{\"a\":1}}",
                     "{\"General\":{},\"StartMenu\":{},\"Taskbar\":{},\"Explorer\":{}}",
                 })
        {
            var ex = Check.Throws<InvalidDataException>(() => SettingsImport.Read(text, new AppSettings()), "read " + text);
            Check.Equal("This isn't a settings file exported from EzShell.", ex.Message, text);
        }
    }

    [Test]
    public static void An_exported_file_brings_its_menu_settings()
    {
        var read = SettingsImport.Read(Export(s => { s.StartMenu.Theme = MenuThemeMode.Dark; s.StartMenu.PinnedItems.Add(@"D:\game.lnk"); }), new AppSettings());
        Check.Equal(MenuThemeMode.Dark, read.Settings.StartMenu.Theme);
        Check.List(new[] { @"D:\game.lnk" }, read.Settings.StartMenu.PinnedItems);
        Check.Equal(0, read.NetworkItems);
        Check.Equal(0, read.UnknownValues);
        Check.True(read.LeftOutMessage == null, "nothing was left out: " + read.LeftOutMessage);
    }

    [Test]
    public static void How_EzShell_starts_updates_and_is_controlled_stays_as_it_is_on_this_PC()
    {
        var text = Export(s =>
        {
            s.General = new GeneralSettings
            {
                RunAtStartup = false, ShowTrayIcon = false, FirstRunCompleted = false,
                AcceptAutomatedInput = true, CheckForUpdates = true, UpdateChannel = UpdateChannel.LatestBuild,
                TrimMemoryWhenIdle = false,
            };
        });
        var here = new AppSettings
        {
            General = { RunAtStartup = true, ShowTrayIcon = true, FirstRunCompleted = true, AcceptAutomatedInput = false, CheckForUpdates = false, UpdateChannel = UpdateChannel.Stable },
        };
        var g = SettingsImport.Read(text, here).Settings.General;
        Check.Equal(true, g.RunAtStartup, "RunAtStartup");
        Check.Equal(true, g.ShowTrayIcon, "ShowTrayIcon");
        Check.Equal(true, g.FirstRunCompleted, "FirstRunCompleted");
        Check.Equal(false, g.AcceptAutomatedInput, "AcceptAutomatedInput");
        Check.Equal(false, g.CheckForUpdates, "CheckForUpdates");
        Check.Equal(UpdateChannel.Stable, g.UpdateChannel, "UpdateChannel");
        Check.Equal(false, g.TrimMemoryWhenIdle, "an ordinary setting comes from the file");
    }

    [Test]
    public static void The_files_Explorer_switches_win_and_a_missing_one_keeps_what_Windows_uses()
    {
        var here = new AppSettings { Explorer = { ClassicAltTab = true, HideHomeInNavPane = false, ClassicContextMenu = true } };
        var e = SettingsImport.Read(Export(s => { s.Explorer.ClassicAltTab = false; s.Explorer.HideHomeInNavPane = true; }), here).Settings.Explorer;
        Check.Equal((bool?)false, e.ClassicAltTab);
        Check.Equal((bool?)true, e.HideHomeInNavPane);
        Check.Equal((bool?)true, e.ClassicContextMenu);
        Check.Equal((bool?)null, e.HideGalleryInNavPane);
    }

    [Test]
    public static void Pins_and_folders_on_a_network_are_left_out_and_counted()
    {
        // The variables are expanded on this PC, so one can hide a server.
        Environment.SetEnvironmentVariable("EZSHELL_TEST_LOCAL", @"C:\Users\test");
        Environment.SetEnvironmentVariable("EZSHELL_TEST_SERVER", @"\\evil\share");
        try
        {
            var text = Export(s =>
            {
                s.StartMenu.PinnedItems = new()
                {
                    @"C:\new.lnk", @"\\evil\share\x.lnk", "//evil/share/x.exe", @"\??\UNC\evil\s\x.exe", @"\\?\UNC\evil\s\x.exe",
                    @"%EZSHELL_TEST_SERVER%\x.exe", "file://evil/share/x.exe", @"  \\evil\s\y.exe", @"shell:AppsFolder\Calc!App", "e:/tools/t.exe",
                };
                s.StartMenu.CustomFolders = new() { new() { Path = @"\\nas\films" }, new() { Path = @"D:\Games" }, new() { Path = @"%EZSHELL_TEST_LOCAL%\Stuff" } };
            });
            var read = SettingsImport.Read(text, new AppSettings());
            Check.List(new[] { @"C:\new.lnk", @"shell:AppsFolder\Calc!App", "e:/tools/t.exe" }, read.Settings.StartMenu.PinnedItems);
            Check.List(new[] { @"D:\Games", @"%EZSHELL_TEST_LOCAL%\Stuff" }, read.Settings.StartMenu.CustomFolders.Select(f => f.Path));
            Check.Equal(8, read.NetworkItems);
            Check.True(read.LeftOutMessage!.StartsWith("8 pinned programs or folders were left out", StringComparison.Ordinal), read.LeftOutMessage!);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EZSHELL_TEST_LOCAL", null);
            Environment.SetEnvironmentVariable("EZSHELL_TEST_SERVER", null);
        }
    }

    [Test]
    public static void Values_this_version_does_not_know_are_counted_and_reported()
    {
        var root = JsonNode.Parse(Export(s => s.StartMenu.Theme = MenuThemeMode.Dark))!;
        root["StartMenu"]!["PowerButtonAction"] = "SelfDestruct";
        var read = SettingsImport.Read(root.ToJsonString(), new AppSettings());
        Check.Equal(1, read.UnknownValues);
        Check.Equal(MenuThemeMode.Dark, read.Settings.StartMenu.Theme);
        Check.True(read.LeftOutMessage!.StartsWith("1 setting in the file isn't known", StringComparison.Ordinal), read.LeftOutMessage!);
    }
}
