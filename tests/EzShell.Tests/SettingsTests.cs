using System.Text.Json;
using System.Text.Json.Nodes;
using EzShell.Core;

namespace EzShell.Tests;

public static class SettingsTests
{
    /// <summary>Settings that differ from the defaults in several places, to see what survives.</summary>
    private static AppSettings Mine() => new()
    {
        General = { RunAtStartup = false, FirstRunCompleted = true },
        StartMenu =
        {
            Theme = MenuThemeMode.Dark, RecentProgramsCount = 7,
            PinnedItems = { @"C:\a.lnk", @"C:\b.lnk" },
            CustomFolders = { new() { Path = @"C:\x", Mode = RightItemMode.Link }, new() { Path = @"C:\y", Mode = RightItemMode.Link } },
        },
        Taskbar = { TintColor = "#80112233" },
    };

    private static string Json(AppSettings s) => JsonSerializer.Serialize(s, AppSettings.JsonOptions);

    private static string Edited(Action<JsonNode> edit)
    {
        var root = JsonNode.Parse(Json(Mine()))!;
        edit(root);
        return root.ToJsonString();
    }

    /// <summary>Parses, and checks that exactly the named values were dropped and the others are still mine.</summary>
    private static AppSettings Parsed(Action<JsonNode> edit, params string[] dropped)
    {
        var found = new List<string>();
        var s = AppSettings.Parse(Edited(edit), found) ?? throw new Exception("the whole file was given up");
        Check.List(dropped.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal), "dropped");
        Check.Equal(false, s.General.RunAtStartup, "RunAtStartup kept");
        Check.Equal(MenuThemeMode.Dark, s.StartMenu.Theme, "theme kept");
        return s;
    }

    [Test]
    public static void A_choice_from_a_newer_version_costs_only_that_setting()
    {
        var s = Parsed(j => j["StartMenu"]!["PowerButtonAction"] = "Explode", "$.StartMenu.PowerButtonAction");
        Check.Equal(PowerAction.ShutDown, s.StartMenu.PowerButtonAction);
        Check.Equal(7, s.StartMenu.RecentProgramsCount);

        s = Parsed(j => j["General"]!["UpdateChannel"] = "Nightly", "$.General.UpdateChannel");
        Check.Equal(UpdateChannel.Auto, s.General.UpdateChannel);
    }

    [Test]
    public static void A_null_switch_gets_its_default()
    {
        var s = Parsed(j => j["StartMenu"]!["ShowPinned"] = null, "$.StartMenu.ShowPinned");
        Check.Equal(true, s.StartMenu.ShowPinned);
        Check.Equal(2, s.StartMenu.PinnedItems.Count);
    }

    [Test]
    public static void Text_or_a_huge_number_where_a_number_belongs_gets_the_default()
    {
        var s = Parsed(j => j["StartMenu"]!["RecentProgramsCount"] = "ten", "$.StartMenu.RecentProgramsCount");
        Check.Equal(10, s.StartMenu.RecentProgramsCount);
        s = Parsed(j => j["StartMenu"]!["RecentProgramsCount"] = 99999999999L, "$.StartMenu.RecentProgramsCount");
        Check.Equal(10, s.StartMenu.RecentProgramsCount);
    }

    [Test]
    public static void Several_bad_values_are_all_left_out_and_the_rest_is_kept()
    {
        var s = Parsed(j => { j["StartMenu"]!["Size"] = "Gigantic"; j["StartMenu"]!["Animations"] = 1; j["Taskbar"]!["WheelVolume"] = "Knob"; },
            "$.StartMenu.Size", "$.StartMenu.Animations", "$.Taskbar.WheelVolume");
        Check.Equal("#80112233", s.Taskbar.TintColor);
    }

    [Test]
    public static void One_bad_pin_or_folder_leaves_the_other_ones()
    {
        var s = Parsed(j => j["StartMenu"]!["PinnedItems"]![0] = 7, "$.StartMenu.PinnedItems[0]");
        Check.List(new[] { @"C:\b.lnk" }, s.StartMenu.PinnedItems);

        s = Parsed(j => j["StartMenu"]!["CustomFolders"]![0]!["Mode"] = "Nope", "$.StartMenu.CustomFolders[0].Mode");
        Check.List(new[] { @"C:\x Menu", @"C:\y Link" }, s.StartMenu.CustomFolders.Select(f => $"{f.Path} {f.Mode}"));
    }

    [Test]
    public static void One_bad_right_column_entry_leaves_the_others_also_with_an_odd_name()
    {
        var s = Parsed(j => j["StartMenu"]!["RightColumn"]!["Music"] = "Tune", "$.StartMenu.RightColumn.Music");
        Check.Equal(RightItemMode.Link, s.StartMenu.RightColumn["Music"]);
        Check.Equal(RightItemMode.Hidden, s.StartMenu.RightColumn["Videos"]);

        var found = new List<string>();
        s = AppSettings.Parse(Edited(j => j["StartMenu"]!["RightColumn"]!["My.Mu[0]sic"] = "Tune"), found)!;
        Check.Equal(1, found.Count, "dropped");
        Check.Equal(13, s.StartMenu.RightColumn.Count);
    }

    [Test]
    public static void A_section_of_the_wrong_shape_gets_its_defaults()
    {
        var s = Parsed(j => j["Taskbar"] = new JsonArray(1), "$.Taskbar");
        Check.Equal("#99202020", s.Taskbar.TintColor);
    }

    [Test]
    public static void Missing_and_null_sections_get_their_defaults()
    {
        foreach (var text in new[] { "{}", "{\"General\":null,\"StartMenu\":null,\"Taskbar\":null,\"Explorer\":null}" })
        {
            var s = AppSettings.Parse(text, new())!;
            Check.Equal(true, s.General.RunAtStartup, text);
            Check.Equal(13, s.StartMenu.RightColumn.Count, text);
            Check.Equal("#99202020", s.Taskbar.TintColor, text);
            Check.True(s.Explorer.ClassicAltTab == null, "an Explorer switch must stay 'leave Windows alone'");
            Check.Equal(0, s.StartMenu.PinnedItems.Count, text);
        }
    }

    [Test]
    public static void An_unknown_extra_setting_is_ignored() =>
        Parsed(j => j["StartMenu"]!["FutureSetting"] = new JsonObject { ["x"] = 1 });

    [Test]
    public static void A_bad_menu_color_is_replaced()
    {
        foreach (var bad in new[] { "purple", "#12345", "", "#80112233" })
            Check.Equal("#1F2A3A", Parsed(j => j["StartMenu"]!["CustomBackgroundColor"] = bad).StartMenu.CustomBackgroundColor, bad);
        Check.Equal("#FFFFFF", Parsed(j => j["StartMenu"]!["CustomTextColor"] = null).StartMenu.CustomTextColor, "null");
        Check.Equal("112233", Parsed(j => j["StartMenu"]!["CustomHighlightColor"] = "112233").StartMenu.CustomHighlightColor);
        Check.Equal(MenuSkin.Modern, Parsed(j => j["StartMenu"]!["Skin"] = 99).StartMenu.Skin);
    }

    [Test]
    public static void A_bad_tint_is_replaced_and_a_tint_without_hash_is_kept()
    {
        foreach (var bad in new[] { "purple", "#12345", "", "#GG000000" })
            Check.Equal("#99202020", Parsed(j => j["Taskbar"]!["TintColor"] = bad).Taskbar.TintColor, bad);
        Check.Equal("#99202020", Parsed(j => j["Taskbar"]!["TintColor"] = null).Taskbar.TintColor, "null");
        foreach (var good in new[] { "112233", "#112233", "80aaBBcc" })
            Check.Equal(good, Parsed(j => j["Taskbar"]!["TintColor"] = good).Taskbar.TintColor);
    }

    [Test]
    public static void Choices_given_as_unknown_numbers_get_their_defaults()
    {
        var s = Parsed(j =>
        {
            j["StartMenu"]!["WinKeyOpens"] = 42;
            j["StartMenu"]!["Size"] = 42;
            j["General"]!["UpdateChannel"] = 42;
            j["StartMenu"]!["RightColumn"]!["Music"] = 42;
        });
        Check.Equal(OpenTarget.ClassicMenu, s.StartMenu.WinKeyOpens);
        Check.Equal(MenuSize.Normal, s.StartMenu.Size);
        Check.Equal(UpdateChannel.Auto, s.General.UpdateChannel);
        Check.Equal(RightItemMode.Link, s.StartMenu.RightColumn["Music"]);
    }

    [Test]
    public static void Out_of_range_counts_and_repeated_entries_are_repaired()
    {
        var s = Mine();
        s.StartMenu.RecentProgramsCount = 500;
        s.StartMenu.PinnedItems = new() { @"C:\a.lnk", " ", @"c:\A.LNK", @"C:\b.lnk" };
        s.StartMenu.CustomFolders = new() { new() { Path = @"C:\x\" }, new() { Path = @"c:\X" }, new() { Path = "  " } };
        s.StartMenu.RightColumn = new() { ["music"] = RightItemMode.Hidden, ["Music"] = RightItemMode.Menu };
        s.Normalize();
        Check.Equal(30, s.StartMenu.RecentProgramsCount);
        Check.List(new[] { @"C:\a.lnk", @"C:\b.lnk" }, s.StartMenu.PinnedItems);
        Check.List(new[] { @"C:\x\" }, s.StartMenu.CustomFolders.Select(f => f.Path));
        Check.Equal(13, s.StartMenu.RightColumn.Count, "right column: one Music, the rest added");
        s.StartMenu.RecentProgramsCount = -3;
        Check.Equal(0, s.Normalize().StartMenu.RecentProgramsCount);
    }

    [Test]
    public static void Text_that_is_not_a_settings_object_is_given_up_as_a_whole()
    {
        string good = Json(Mine());
        foreach (var text in new[] { "", "null", "[]", "7", "{", good[..200], new string('\0', 50) })
            Check.True(AppSettings.Parse(text, new()) == null, "accepted: " + text.Replace('\0', '0'));
    }

    [Test]
    public static void Saved_settings_load_back_unchanged()
    {
        TestData.Fresh();
        var s = Mine();
        s.Explorer.ClassicAltTab = false;
        int saved = 0;
        s.Saved += (_, _) => saved++;
        s.Save();
        Check.Equal(1, saved, "Saved raised");
        Check.Equal(Json(s), Json(AppSettings.Load()));
        Check.True(!File.Exists(AppSettings.FilePath + ".bad"), "a good file needs no .bad copy");
    }

    [Test]
    public static void Names_typed_by_hand_may_have_other_capitals() =>
        Check.Equal(false, AppSettings.Parse("{ \"startMenu\": { \"enabled\": false } }", [])!.StartMenu.Enabled);

    [Test]
    public static void A_first_start_uses_the_defaults_and_writes_nothing()
    {
        TestData.Fresh();
        var s = AppSettings.Load();
        Check.Equal(false, s.General.FirstRunCompleted);
        Check.Equal(false, s.FileWasLocked);
        Check.True(!File.Exists(AppSettings.FilePath), "Load created the file");
    }

    [Test]
    public static void A_damaged_file_loads_as_defaults_and_is_kept_for_inspection()
    {
        TestData.Fresh();
        File.WriteAllText(AppSettings.FilePath, "{ \"General\": {");
        var s = AppSettings.Load();
        Check.Equal(true, s.General.RunAtStartup);
        Check.Equal(false, s.FileWasLocked);
        Check.Equal("{ \"General\": {", File.ReadAllText(AppSettings.FilePath + ".bad"));
    }

    [Test]
    public static void A_file_with_one_bad_value_is_copied_before_it_can_be_replaced()
    {
        TestData.Fresh();
        string text = Edited(j => j["StartMenu"]!["Size"] = "Gigantic");
        File.WriteAllText(AppSettings.FilePath, text);
        Check.Equal(MenuThemeMode.Dark, AppSettings.Load().StartMenu.Theme);
        Check.Equal(text, File.ReadAllText(AppSettings.FilePath + ".bad"));
    }

    [Test]
    public static void A_file_that_is_still_being_written_is_not_taken_for_damaged()
    {
        TestData.Fresh();
        string text = Json(Mine());
        File.WriteAllText(AppSettings.FilePath, text[..(text.Length / 2)]);
        using var rest = new Timer(_ => File.WriteAllText(AppSettings.FilePath, text), null, 300, Timeout.Infinite);
        var s = AppSettings.Load();
        Check.Equal(text, Json(s));
        Check.True(!File.Exists(AppSettings.FilePath + ".bad"), "the file isn't damaged");
    }

    [Test]
    public static void A_file_another_program_has_open_for_writing_counts_as_locked()
    {
        if (!OperatingSystem.IsWindows()) throw new SkipException("only Windows knows how others opened a file");
        TestData.Fresh();
        using var writer = new FileStream(AppSettings.FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        Check.Throws<IOException>(() => SafeFile.Read(AppSettings.FilePath, seconds: 0), "reading");
    }

    [Test]
    public static void A_file_with_a_bad_value_that_cannot_be_copied_is_never_overwritten()
    {
        TestData.Fresh();
        string text = Edited(j => j["StartMenu"]!["Size"] = "Gigantic");
        File.WriteAllText(AppSettings.FilePath, text);
        Directory.CreateDirectory(AppSettings.FilePath + ".bad"); // in the way of the copy
        var s = AppSettings.Load();
        Check.Equal(true, s.FileWasLocked);
        Check.Throws<IOException>(s.Save, "Save without a copy of the original");
        Check.Equal(text, File.ReadAllText(AppSettings.FilePath));
    }

    // Takes about 5 seconds: Load waits that long for the other program to let go.
    [Test]
    public static void A_locked_settings_file_is_never_overwritten()
    {
        TestData.Fresh();
        Mine().Save();
        string before = File.ReadAllText(AppSettings.FilePath);
        AppSettings loaded;
        using (new FileStream(AppSettings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            loaded = AppSettings.Load();
        Check.Equal(true, loaded.FileWasLocked);
        Check.Equal(false, loaded.General.CheckForUpdates, "update checks, which the user may have switched off");
        // The lock is gone by now, and the defaults still must not replace the user's file.
        Check.Throws<IOException>(loaded.Save, "Save after a locked load");
        Check.Equal(before, File.ReadAllText(AppSettings.FilePath));
        Check.True(!File.Exists(AppSettings.FilePath + ".bad"), "the file isn't damaged");
    }

    [Test]
    public static void A_brief_lock_on_the_settings_file_is_waited_out()
    {
        TestData.Fresh();
        Mine().Save();
        var held = new FileStream(AppSettings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        using var release = new Timer(_ => held.Dispose(), null, 300, Timeout.Infinite);
        var s = AppSettings.Load();
        Check.Equal(false, s.FileWasLocked);
        Check.Equal(MenuThemeMode.Dark, s.StartMenu.Theme);
    }
}
