using System.IO;
using System.Text.Json;
using EzShell.Core;
using EzShell.Settings;

namespace EzShell.Tests;

public class SettingsTests
{
    private static readonly string Defaults = JsonSerializer.Serialize(new AppSettings(), AppSettings.JsonOptions);

    [Fact]
    public void Defaults_survive_a_round_trip()
    {
        var loaded = AppSettings.Parse(Defaults, out var dropped);
        Assert.Equal(Defaults, JsonSerializer.Serialize(loaded, AppSettings.JsonOptions));
        Assert.Empty(dropped);
    }

    [Fact]
    public void Damaged_values_do_not_cost_the_good_ones()
    {
        var s = AppSettings.Parse("""
            {"General":{"FirstRunCompleted":true,"UpdateChannel":"Weird","RunAtStartup":"yes"},
             "startmenu":{"Theme":"Purple","PinnedItems":["a.lnk",5,"b.lnk"],
                          "CustomFolders":[{"Path":"C:\\X","Mode":"Bogus"},{"Path":"C:\\Y","Mode":"Link"}],
                          "RightColumn":{"Music":"Hidden","Run":"??"},"CustomTextColor":"zz"},
             "Taskbar":{"TintColor":"8020"},"Explorer":{"ClassicAltTab":1,"HideHomeInNavPane":true}}
            """, out var dropped)!;
        Assert.Equal(new[] { "a.lnk", "b.lnk" }, s.StartMenu.PinnedItems);
        Assert.True(s.General.FirstRunCompleted);
        Assert.Equal(ThemeMode.Auto, s.StartMenu.Theme);
        Assert.Equal(new[] { @"C:\X", @"C:\Y" }, s.StartMenu.CustomFolders.Select(f => f.Path));
        Assert.Equal(RightItemMode.Hidden, s.StartMenu.RightColumn["music"]);
        Assert.Equal("#99202020", s.Taskbar.TintColor);
        Assert.Equal("#FFFFFF", s.StartMenu.CustomTextColor);
        Assert.True(s.Explorer.HideHomeInNavPane);
        Assert.Null(s.Explorer.ClassicAltTab);
        Assert.Contains("StartMenu.Theme", dropped);
    }

    [Theory]
    [InlineData("\0\0\0")]
    [InlineData("[]")]
    [InlineData("")]
    public void Text_that_is_not_settings_is_not_taken_for_defaults(string text) => Assert.Null(AppSettings.Parse(text, out _));

    [Theory]
    [InlineData("""{"general":{}}""")]
    [InlineData("""{"x":1}""")]
    [InlineData("{")]
    public void Import_refuses_unrelated_and_partial_files(string text) =>
        Assert.Throws<InvalidDataException>(() => SettingsImport.Parse(text));

    [Fact]
    public void Import_accepts_an_export() => Assert.NotNull(SettingsImport.Parse(Defaults));

    [Theory]
    [InlineData("ab", "bac", "ab", "bac")] // same pins in the older state: take them as they are now
    [InlineData("xy", "yz", "ax", "az")]   // older state from before an import: only the changes carry over
    public void Undo_keeps_pins_changed_in_the_menu(string before, string after, string target, string expected)
    {
        static string[] Pins(string s) => s.Select(c => c.ToString()).ToArray();
        Assert.Equal(Pins(expected), SettingsImport.CarryPins(Pins(before), Pins(after), Pins(target)));
    }

    [Fact]
    public void Writing_keeps_the_previous_file()
    {
        string dir = Directory.CreateTempSubdirectory("EzShell.Tests").FullName;
        try
        {
            string file = Path.Combine(dir, "a.json");
            DurableFile.WriteAllText(file, "1", file + ".bak");
            DurableFile.WriteAllText(file, "2", file + ".bak");
            Assert.Equal("2", DurableFile.ReadAllText(file));
            Assert.Equal("1", DurableFile.ReadAllText(file + ".bak"));
            Assert.Null(DurableFile.ReadAllText(file + ".none"));
            Assert.False(File.Exists(file + ".tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private const string Mine = @"C:\I\EzShell.exe", Other = @"C:\Other\EzShell.exe";

    [Theory]
    [InlineData(null, false, false, true)]
    [InlineData("\"c:\\i\\ezshell.exe\"", true, false, false)]
    [InlineData("\"" + Other + "\"", false, true, false)] // a portable copy leaves the installed one alone
    [InlineData("\"" + Other + "\"", false, false, true)] // that copy is gone
    [InlineData("\"" + Other + "\"", true, true, true)]   // the installed copy takes over
    public void Startup_entry_is_repaired_only_when_wrong(string? entry, bool installed, bool otherExists, bool repair) =>
        Assert.Equal(repair, StartupRegistration.NeedsRepair(entry, Mine, installed, f => otherExists && f == Other));

    [Fact]
    public async Task A_stalled_download_ends()
    {
        var dst = new MemoryStream();
        await Assert.ThrowsAsync<TimeoutException>(() => Updater.CopyAsync(new StalledStream(), dst, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(3, dst.Length);
    }

    [Theory]
    [InlineData("0.2.0", "0.1.9", 1)]
    [InlineData("0.2.0-beta.2", "0.2.0-beta.10", -1)]
    [InlineData("0.2.0", "0.2.0-rc.1", 1)]
    [InlineData("0.2.0", "0.2.0", 0)]
    public void Versions_are_ordered(string a, string b, int expected) => Assert.Equal(expected, Math.Sign(SemVer.Compare(a, b)));

    private sealed class StalledStream : MemoryStream
    {
        private int _reads;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_reads++ == 0) return 3;
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }
}
