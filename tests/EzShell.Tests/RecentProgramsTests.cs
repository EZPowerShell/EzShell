using System.Text.Json;
using EzShell.StartMenu;

namespace EzShell.Tests;

public static class RecentProgramsTests
{
    private static string FilePath => TestData.PathOf("recent.json");
    private static readonly HashSet<string> Nothing = new();

    private static RecentItem Item(string path, int count, double daysAgo) =>
        new() { Path = path, Name = path, Count = count, LastUsed = DateTime.UtcNow.AddDays(-daysAgo) };

    private static RecentPrograms Loaded(params RecentItem?[] items)
    {
        TestData.Fresh();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(items));
        var r = new RecentPrograms();
        r.Load();
        return r;
    }

    private static AppEntry App(string path, string name, AppKind kind = AppKind.Program) => new(name, path, kind);

    /// <summary>Saving happens on another thread, which can have to wait for this one to close the file.</summary>
    private static RecentPrograms Reloaded(Func<RecentPrograms, bool> arrived)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            var r = new RecentPrograms();
            if (File.Exists(FilePath)) r.Load();
            if (arrived(r)) return r;
            if (DateTime.UtcNow > until) throw new Exception("the change never reached recent.json");
            Thread.Sleep(50);
        }
    }

    [Test]
    public static void The_list_weighs_how_often_against_how_long_ago()
    {
        var r = Loaded(Item("often, long ago", 40, 100), Item("twice last week", 2, 7), Item("often, this week", 10, 3),
                       Item("once today", 1, 0.1), Item("once last month", 1, 30));
        Check.List(new[] { "often, this week", "once today", "twice last week", "often, long ago", "once last month" },
            r.Top(10, Nothing).Select(i => i.Path));
    }

    [Test]
    public static void Pinned_programs_are_left_out_and_the_list_has_the_asked_length()
    {
        var r = Loaded(Item("a", 5, 1), Item("b", 4, 1), Item("c", 3, 1));
        Check.List(new[] { "b" }, r.Top(1, new HashSet<string> { "a" }).Select(i => i.Path));
        Check.Equal(0, r.Top(0, Nothing).Count);
        Check.Equal(0, r.Top(-1, Nothing).Count);
    }

    [Test]
    public static void Launches_are_counted_per_program_and_saved()
    {
        TestData.Fresh();
        var r = new RecentPrograms();
        r.Record(App(@"C:\Tool.exe", "Tool"));
        r.Record(App(@"c:\TOOL.EXE", "Tool 2"));
        Check.Equal(2, r.CountFor(@"C:\tool.exe"));
        Check.Equal(0, r.CountFor(@"C:\other.exe"));
        var again = Reloaded(x => x.CountFor(@"C:\Tool.exe") == 2);
        Check.List(new[] { "Tool 2" }, again.Top(5, Nothing).Select(i => i.Name));
    }

    [Test]
    public static void A_launch_is_saved_although_another_program_has_the_file_open()
    {
        var r = Loaded(Item(@"C:\a.exe", 5, 1));
        var open = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var close = new Timer(_ => open.Dispose(), null, 300, Timeout.Infinite);
        r.Record(App(@"C:\b.exe", "b"));
        Check.Equal(1, r.CountFor(@"C:\b.exe"), "the menu doesn't wait for the file");
        Reloaded(x => x.CountFor(@"C:\b.exe") == 1 && x.CountFor(@"C:\a.exe") == 5);
    }

    [Test]
    public static void Settings_pages_are_not_remembered()
    {
        TestData.Fresh();
        var r = new RecentPrograms();
        r.Record(App("ms-settings:display", "Display", AppKind.Setting));
        Check.Equal(0, r.CountFor("ms-settings:display"));
        Check.Equal(0, r.Top(5, Nothing).Count);
    }

    [Test]
    public static void A_removed_program_stays_removed()
    {
        var r = Loaded(Item(@"C:\a.exe", 5, 1), Item(@"C:\b.exe", 4, 1));
        r.Remove(@"C:\A.EXE");
        Check.Equal(0, r.CountFor(@"C:\a.exe"));
        Reloaded(x => x.CountFor(@"C:\a.exe") == 0 && x.CountFor(@"C:\b.exe") == 4);
    }

    [Test]
    public static void Only_the_programs_that_matter_are_kept_when_the_list_grows_long()
    {
        var items = Enumerable.Range(0, 200).Select(i => Item($"p{i}", i < 100 ? 50 : 1, 20)).ToArray();
        var r = Loaded(items);
        r.Record(App("new", "new"));
        var kept = r.Top(1000, Nothing).Select(i => i.Path).ToHashSet();
        Check.Equal(150, kept.Count);
        Check.True(kept.Contains("new"), "the program just started was dropped");
        Check.True(Enumerable.Range(0, 100).All(i => kept.Contains($"p{i}")), "a much used program was dropped");
        Reloaded(x => x.Top(1000, Nothing).Count == 150);
    }

    [Test]
    public static void A_hand_edited_file_is_tidied_while_loading()
    {
        var r = Loaded(Item("a", 2, 1), null, Item("A", 3, 9), Item("  ", 9, 1), Item("b", -5, 1));
        Check.Equal(5, r.CountFor("a"), "duplicates add up");
        Check.Equal(0, r.CountFor("b"), "a negative count");
        Check.List(new[] { "a", "b" }, r.Top(10, Nothing).Select(i => i.Path));
    }

    [Test]
    public static void A_damaged_file_gives_an_empty_list_and_is_kept_for_inspection()
    {
        TestData.Fresh();
        File.WriteAllText(FilePath, "[{");
        var r = new RecentPrograms();
        r.Load();
        Check.Equal(0, r.Top(10, Nothing).Count);
        Check.Equal("[{", File.ReadAllText(FilePath + ".bad"));
    }
}
