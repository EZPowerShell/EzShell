using EzShell.Core;

namespace EzShell.Tests;

/// <summary>EzShell was called ShellRevive once. Its settings and registry backup move to EzShell's folder.</summary>
public static class LegacyMigrationTests
{
    private static readonly string Old = TestData.PathOf("ShellRevive"), New = TestData.PathOf("EzShell");

    private static void Files(string dir, params string[] names)
    {
        Directory.CreateDirectory(dir);
        foreach (var name in names) File.WriteAllText(Path.Combine(dir, name), "from " + Path.GetFileName(dir));
    }

    private static void Moved(bool expected, params string[] files)
    {
        Check.Equal(expected, LegacyMigration.MoveData(Old, New), "moved");
        Check.List(files, Directory.GetFiles(New).Order(StringComparer.Ordinal).Select(f => $"{Path.GetFileName(f)} {File.ReadAllText(f)}"));
    }

    [Test]
    public static void Everything_moves_when_EzShell_has_no_folder_yet()
    {
        TestData.Fresh();
        Files(Old, "settings.json", "backup.json", "recent.json", "shellrevive.log");
        Moved(true, "backup.json from ShellRevive", "ezshell.log.old from ShellRevive", "recent.json from ShellRevive", "settings.json from ShellRevive");
        Check.True(!Directory.Exists(Old), "the old folder is still there");
        Check.Equal(false, LegacyMigration.MoveData(Old, New), "a second time");
    }

    [Test]
    public static void Everything_moves_when_EzShell_has_only_written_its_log()
    {
        TestData.Fresh();
        Files(Old, "settings.json", "backup.json");
        Files(New, "ezshell.log");
        Moved(true, "backup.json from ShellRevive", "ezshell.log from EzShell", "settings.json from ShellRevive");
    }

    [Test]
    public static void Files_EzShell_already_has_are_kept_and_a_missing_backup_still_moves()
    {
        TestData.Fresh();
        Files(Old, "settings.json", "backup.json");
        Files(New, "settings.json");
        Moved(true, "backup.json from ShellRevive", "settings.json from EzShell");
        Check.True(File.Exists(Path.Combine(Old, "settings.json")), "a file that wasn't moved was deleted");
        Moved(false, "backup.json from ShellRevive", "settings.json from EzShell");
    }
}
