using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using EzShell.Core;

namespace EzShell.Tests;

/// <summary>The log, and the edges of reading settings and translating the settings window.</summary>
public static class CoreTests
{
    [Test]
    public static void Log_times_look_the_same_in_every_region()
    {
        var time = new DateTime(2026, 12, 26, 13, 5, 9, 7);
        var before = CultureInfo.CurrentCulture;
        try
        {
            // Thailand counts years from 543 BC, Saudi Arabia uses another calendar, Finland writes 13.05.09.
            foreach (var region in new[] { "th-TH", "ar-SA", "fi-FI", "en-US" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(region);
                Check.Equal("2026-12-26 13:05:09.007", Log.Stamp(time), region);
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Test]
    public static void An_exported_file_with_other_capitals_is_imported_like_settings_json_is_read()
    {
        var s = new AppSettings();
        s.StartMenu.Theme = MenuThemeMode.Dark;
        string text = JsonSerializer.Serialize(s, AppSettings.JsonOptions)
            .Replace("\"General\"", "\"general\"").Replace("\"RunAtStartup\"", "\"runAtStartup\"")
            .Replace("\"StartMenu\"", "\"startMenu\"").Replace("\"WinKeyOpens\"", "\"winkeyopens\"")
            .Replace("\"Taskbar\"", "\"TASKBAR\"").Replace("\"Explorer\"", "\"explorer\"");
        Check.Equal(MenuThemeMode.Dark, AppSettings.Parse(text, [])!.StartMenu.Theme, "read as settings.json");
        Check.Equal(MenuThemeMode.Dark, SettingsImport.Read(text, new AppSettings()).Settings.StartMenu.Theme, "imported");
    }

    [Test]
    public static void A_folder_with_an_unknown_mode_number_stays_and_gets_the_usual_mode()
    {
        var s = AppSettings.Parse("""{ "StartMenu": { "CustomFolders": [ { "Path": "C:\\x", "Mode": 7 }, { "Path": "C:\\y", "Mode": "Link" } ] } }""", [])!;
        Check.List(new[] { @"C:\x Menu", @"C:\y Link" }, s.StartMenu.CustomFolders.Select(f => $"{f.Path} {f.Mode}"));
    }

    /// <summary>L.Apply names the properties it translates, so a text property that a row gets later is easily forgotten there.</summary>
    [Test]
    public static void Every_text_of_a_settings_row_is_translated()
    {
        string src = SourceDir();
        string row = File.ReadAllText(Path.Combine(src, "Settings", "SettingRow.cs"));
        string xaml = File.ReadAllText(Path.Combine(src, "Settings", "SettingsWindow.xaml"));
        string apply = File.ReadAllText(Path.Combine(src, "Core", "L.cs"));
        var texts = Regex.Matches(row, @"Register\(nameof\((\w+)\), typeof\(string\)").Select(m => m.Groups[1].Value).ToList();
        Check.True(texts.Contains("Title") && texts.Contains("Description"), "the text properties of SettingRow weren't found");
        foreach (var name in texts)
        {
            // Set to a plain text somewhere in the window, not only bound.
            if (!Regex.IsMatch(xaml, $@"\s{name}=""[^""{{]")) continue;
            Check.True(apply.Contains($"SettingRow.{name}Property", StringComparison.Ordinal), $"L.Apply doesn't translate SettingRow.{name}");
        }
    }

    private static string SourceDir([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "EzShell"));
}
