using System.Text.Json;
using EzShell.Core;
using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>The Start menu's lists: recent programs, the app index, search results and the account picture.</summary>
public static class StartMenuTests
{
    private static string RecentFile => TestData.PathOf("recent.json");
    private static readonly HashSet<string> Nothing = new();

    [Test]
    public static void Recent_programs_survive_a_start_while_another_program_has_the_file_open()
    {
        TestData.Fresh();
        var saved = new[]
        {
            new RecentItem { Path = "old.lnk", Name = "Old", Count = 5, LastUsed = DateTime.UtcNow.AddDays(-1) },
            new RecentItem { Path = "both.lnk", Name = "Both", Count = 2, LastUsed = DateTime.UtcNow.AddDays(-2) },
        };
        File.WriteAllText(RecentFile, JsonSerializer.Serialize(saved));

        var r = new RecentPrograms();
        using (new FileStream(RecentFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { SafeFile.Read(RecentFile, seconds: 0); }
            catch (IOException) { goto locked; }
            catch (UnauthorizedAccessException) { goto locked; }
            throw new SkipException("this system lets a file be read while another handle has it for itself");
        locked:
            r.Load();
            Check.Equal(0, r.Top(10, Nothing).Count, "nothing can be read yet");
            r.Record(new AppEntry("Both", "both.lnk", AppKind.Shortcut));
            r.Record(new AppEntry("New", "new.lnk", AppKind.Shortcut));
        }
        Check.True(!File.Exists(RecentFile + ".bad"), "a locked file is not a damaged one");
        Check.Equal("[both.lnk:2, old.lnk:5]", Counts(JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(RecentFile))!),
            "the file is left alone while it can't be read");

        Check.Equal("[both.lnk:3, new.lnk:1, old.lnk:5]", Counts(r.Top(10, Nothing)), "the file's programs and the ones opened since");
        Check.Equal(5, r.CountFor("OLD.LNK"), "counts for the search");

        var until = DateTime.UtcNow.AddSeconds(5); // saving happens on another thread
        while (true)
        {
            string onDisk = "";
            try { onDisk = Counts(JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(RecentFile))!); } catch (IOException) { }
            if (onDisk == "[both.lnk:3, new.lnk:1, old.lnk:5]") break;
            if (DateTime.UtcNow > until) throw new Exception($"the merged list never reached recent.json: {onDisk}");
            Thread.Sleep(50);
        }
    }

    private static string Counts(IEnumerable<RecentItem> items) =>
        "[" + string.Join(", ", items.OrderBy(i => i.Path, StringComparer.Ordinal).Select(i => $"{i.Path}:{i.Count}")) + "]";

    [Test]
    public static void Opening_the_menu_starts_no_second_pass_over_the_programs()
    {
        long stale = (long)AppIndex.StaleAfter.TotalMilliseconds;
        Check.Equal(true, AppIndex.NeedsRefresh(stale, scheduled: false, building: false), "old and nothing on its way");
        Check.Equal(false, AppIndex.NeedsRefresh(stale - 1, scheduled: false, building: false), "new enough");
        Check.Equal(false, AppIndex.NeedsRefresh(stale, scheduled: true, building: false), "one is scheduled");
        Check.Equal(false, AppIndex.NeedsRefresh(long.MaxValue / 2, scheduled: false, building: true), "the first pass is still running");
    }

    [Test]
    public static void A_search_whose_files_are_gone_says_that_nothing_matches()
    {
        Check.Equal(true, FileSearch.LeavesNothing(files: 0, shown: 1), "no files, no programs: only the empty message is counted");
        Check.Equal(false, FileSearch.LeavesNothing(files: 0, shown: 3), "programs are still listed");
        Check.Equal(false, FileSearch.LeavesNothing(files: 2, shown: 1), "other files took their place");
    }

    [Test]
    public static void The_account_picture_is_read_as_large_as_the_screen_shows_it()
    {
        Check.Equal(96, UserInfo.AccountPicturePixels(44, 1.0), "100%: as before");
        Check.Equal(96, UserInfo.AccountPicturePixels(44, 2.0), "88 pixels fit in 96");
        Check.Equal(130, UserInfo.AccountPicturePixels(52, 2.5), "large menu at 250%");
        Check.Equal(448, UserInfo.AccountPicturePixels(52, 10), "no more than Windows has");
    }
}
