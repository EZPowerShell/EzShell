using System.IO;
using Microsoft.Win32;

namespace EzShell.Core;

/// <summary>
/// One-time move from the app's previous name (ShellRevive): keeps settings, pinned items and — most
/// importantly — the tweak backup that "Restore all Windows defaults" and uninstall depend on.
/// Also deletes the GitHub token that EzShell 0.1.x could store.
/// </summary>
public static class LegacyMigration
{
    private const string OldName = "ShellRevive";

    public static void Run()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var oldDir = Path.Combine(appData, OldName);
            if (MoveData(oldDir, AppSettings.DataDir)) Log.Info($"Migrated data from {oldDir}");
        }
        catch (Exception ex)
        {
            Log.Error("Migrating the old ShellRevive data folder failed", ex);
        }

        try
        {
            // It was for updates while the repository was private. Nothing uses it any more.
            File.Delete(Path.Combine(AppSettings.DataDir, "update-token.bin")); // does nothing when it isn't there
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex)
        {
            Log.Warn($"Deleting the old update token failed: {ex.Message}");
        }

        try
        {
            // The old autostart entry would launch the old exe alongside this one.
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (run?.GetValue(OldName) != null)
            {
                run.DeleteValue(OldName, throwOnMissingValue: false);
                Log.Info("Removed the old ShellRevive autostart entry");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Removing the old ShellRevive autostart entry failed", ex);
        }
    }

    /// <summary>
    /// Moves every file that EzShell doesn't have yet. Whether its folder exists says nothing: it does as soon as one
    /// line was written to the log. Returns true when something was moved.
    /// </summary>
    internal static bool MoveData(string oldDir, string newDir)
    {
        if (!Directory.Exists(oldDir)) return false;
        Directory.CreateDirectory(newDir);
        bool moved = false;
        foreach (var file in Directory.GetFiles(oldDir))
        {
            string name = Path.GetFileName(file);
            var target = Path.Combine(newDir, name == "shellrevive.log" ? "ezshell.log.old" : name);
            if (File.Exists(target)) continue;
            try
            {
                SafeFile.Retry(1, () => { File.Move(file, target); return true; });
                moved = true;
            }
            catch (Exception ex) { Log.Error($"Moving {file} failed", ex); }
        }
        if (!Directory.EnumerateFileSystemEntries(oldDir).Any()) Directory.Delete(oldDir);
        return moved;
    }
}
