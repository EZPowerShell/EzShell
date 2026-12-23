using System.Text.Json;
using EzShell.Core;
using EzShell.Tweaks;

namespace EzShell.Tests;

/// <summary>The parts of the backup and the switches that need no registry. RegistryRoundTripTests has the rest.</summary>
public static class RegistryBackupTests
{
    private static string Copy => TestData.PathOf("backup.copy.json");

    // An entry whose saved value is missing: restoring it fails before the registry is touched.
    private static string Unrestorable(params string[] keys) => JsonSerializer.Serialize(new BackupFile
    {
        Entries = keys.Select(k => new BackupEntry { Type = "value", Key = k, Name = "v", Existed = true }).ToList(),
    });

    /// <summary>The keys the backup holds, as a new process reads it. Restores nothing.</summary>
    private static List<string> Recorded()
    {
        TestData.ForgetBackup();
        var keys = new List<string>();
        RegistryBackup.RevertMatching(e => { keys.Add(e.Key); return false; });
        return keys;
    }

    [Test]
    public static void Only_a_switch_that_was_moved_is_written()
    {
        var before = new ExplorerSettings
        {
            ClassicContextMenu = false, HideHomeInNavPane = true, HideGalleryInNavPane = null, DisableWebSearchInStart = null, ClassicAltTab = true,
        };
        var after = new ExplorerSettings
        {
            ClassicContextMenu = true, HideHomeInNavPane = true, HideGalleryInNavPane = false, DisableWebSearchInStart = null, ClassicAltTab = null,
        };
        Check.List(new[] { "explorer.classicmenu", "explorer.hidegallery" }, TweakEngine.Changed(before, after));
        Check.List(Array.Empty<string>(), TweakEngine.Changed(before, before), "nothing moved");
    }

    [Test]
    public static void A_backup_file_that_is_cut_off_or_incomplete_is_not_accepted()
    {
        foreach (var text in new[]
                 {
                     "", new string('\0', 300), "{\"Entries\":[{\"Type\":\"val", "[]", "null",
                     "{\"Entries\":null}", "{\"Entries\":[null]}", "{\"Entries\":[{\"Type\":\"value\"}]}",
                 })
            Check.True(RegistryBackup.Parse(text) == null, "accepted: " + text.Replace('\0', '0'));
        Check.Equal(2, RegistryBackup.Parse(Unrestorable("a", "b"))!.Entries.Count);
    }

    [Test]
    public static void A_damaged_or_missing_main_copy_falls_back_to_the_second_copy()
    {
        foreach (var main in new[] { new string('\0', 300), "{\"Entries\":null}", null })
        {
            TestData.Fresh();
            if (main != null) File.WriteAllText(RegistryBackup.FilePath, main);
            File.WriteAllText(Copy, Unrestorable("from the copy"));
            Check.List(new[] { "from the copy" }, Recorded(), main == null ? "main copy missing" : "main copy damaged");
        }
    }

    [Test]
    public static void A_second_copy_that_could_not_be_updated_is_never_used()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable("a", "b"));
        File.WriteAllText(Copy, Unrestorable("a", "b"));
        BackupEntry? a = null;
        RegistryBackup.RevertMatching(e => { a ??= e; return false; });
        Directory.CreateDirectory(Copy + ".tmp"); // in the way of writing the copy
        RegistryBackup.Remove(a!);
        Check.List(new[] { "b" }, Recorded());
        Check.Equal(2, RegistryBackup.Parse(File.ReadAllText(Copy))!.Entries.Count, "the copy is still the old one");

        File.WriteAllText(RegistryBackup.FilePath, "{");
        Check.Equal(true, Check.Throws<BackupException>(() => Recorded(), "reading the old copy").Damaged);
    }

    [Test]
    public static void A_second_copy_is_used_again_once_it_could_be_updated()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable("a", "b"));
        File.WriteAllText(TestData.PathOf("backup.copy.outdated"), "");
        BackupEntry? a = null;
        RegistryBackup.RevertMatching(e => { a ??= e; return false; });
        RegistryBackup.Remove(a!);
        File.Delete(RegistryBackup.FilePath);
        Check.List(new[] { "b" }, Recorded());
    }

    [Test]
    public static void Restore_all_does_not_leave_a_locked_second_copy_in_use()
    {
        if (!OperatingSystem.IsWindows()) throw new SkipException("only Windows refuses to delete an open file");
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable());
        File.WriteAllText(Copy, Unrestorable("a"));
        RestoreResult r;
        using (new FileStream(Copy, FileMode.Open, FileAccess.Read, FileShare.Read))
            r = RegistryBackup.RestoreAll();
        Check.Equal(true, r.Complete);
        Check.True(File.Exists(Copy), "the copy was locked");
        Check.List(Array.Empty<string>(), Recorded());
        Check.Equal(true, RegistryBackup.RestoreAll().Complete, "the next restore");
        Check.True(Directory.GetFiles(AppSettings.DataDir, "backup*").Length == 0, "the next restore cleans up");
    }

    [Test]
    public static void Restore_all_says_so_when_the_saved_originals_stay_behind()
    {
        if (!OperatingSystem.IsWindows()) throw new SkipException("only Windows refuses to delete an open file");
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable("a"));
        BackupEntry? a = null;
        RegistryBackup.RevertMatching(e => { a = e; return false; });
        RestoreResult r;
        using (new FileStream(RegistryBackup.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            RegistryBackup.Remove(a!); // put back, but the file can't be updated
            r = RegistryBackup.RestoreAll();
        }
        Check.Equal(false, r.Complete);
        Check.True(r.Message!.StartsWith("Your Windows settings were put back", StringComparison.Ordinal), r.Message);
        Check.Equal(true, RegistryBackup.RestoreAll().Complete, "the next restore");
        Check.List(Array.Empty<string>(), Recorded());
    }

    [Test]
    public static void With_both_copies_damaged_no_new_original_is_recorded_over_them()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, "{");
        File.WriteAllText(Copy, "{");
        var ex = Check.Throws<BackupException>(() => RegistryBackup.EnsureValue("k", "v"), "EnsureValue");
        Check.Equal(true, ex.Damaged);
        Check.Equal("{", File.ReadAllText(RegistryBackup.FilePath));
        Check.Equal("{", File.ReadAllText(Copy));
    }

    [Test]
    public static void Restore_all_says_the_backup_is_damaged_sets_it_aside_and_starts_over()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, "{");
        File.WriteAllText(Copy, "{");
        var r = TweakEngine.RestoreAll();
        Check.Equal(false, r.Complete);
        Check.True(r.Message!.StartsWith("Windows settings weren't put back", StringComparison.Ordinal) && r.Message.Contains("damaged"), r.Message);
        Check.Equal(2, Directory.GetFiles(AppSettings.DataDir, "backup*.corrupt-*").Length, "files set aside");
        Check.True(!File.Exists(RegistryBackup.FilePath) && !File.Exists(Copy), "the damaged files are still in the way");
        Check.Equal(true, TweakEngine.RestoreAll().Complete, "the next restore");
    }

    [Test]
    public static void Restore_all_keeps_a_backup_another_program_is_using()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable("a"));
        RestoreResult r;
        using (new FileStream(RegistryBackup.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            r = TweakEngine.RestoreAll();
        Check.Equal(false, r.Complete);
        Check.True(r.Message!.Contains("another program"), r.Message);
        Check.True(File.Exists(RegistryBackup.FilePath), "the backup was moved or deleted");
    }

    [Test]
    public static void A_value_that_cannot_be_put_back_is_reported_and_stays_recorded()
    {
        TestData.Fresh();
        File.WriteAllText(RegistryBackup.FilePath, Unrestorable("a"));
        var r = TweakEngine.RestoreAll();
        Check.Equal(new RestoreResult(0, 1), r);
        Check.Equal(false, r.Complete);
        Check.Equal("One Windows setting couldn't be put back. EzShell still has the saved values, so you can try again.", r.Message);
        Check.List(new[] { "a" }, Recorded());
        Check.True(File.Exists(Copy), "the second copy is kept too");
    }

    [Test]
    public static void Restore_all_with_nothing_recorded_is_complete()
    {
        TestData.Fresh();
        var r = TweakEngine.RestoreAll();
        Check.Equal(new RestoreResult(0, 0), r);
        Check.Equal(true, r.Complete);
        Check.True(r.Message == null, "no message");
    }

    [Test]
    public static void Restore_results_add_up_and_keep_the_problem()
    {
        var sum = new RestoreResult(2, 1).Add(new RestoreResult(1, 1, "of this")).Add(new RestoreResult(0, 0));
        Check.Equal(new RestoreResult(3, 2, "of this"), sum);
        Check.True(new RestoreResult(1, 2).Message!.StartsWith("2 Windows settings", StringComparison.Ordinal), "two failures");
        Check.Equal(true, new RestoreResult(5, 0).Complete);
    }
}
