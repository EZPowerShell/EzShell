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
            if (Directory.Exists(oldDir) && !Directory.Exists(AppSettings.DataDir))
            {
                Directory.Move(oldDir, AppSettings.DataDir);
                var oldLog = Path.Combine(AppSettings.DataDir, "shellrevive.log");
                if (File.Exists(oldLog)) File.Move(oldLog, Path.Combine(AppSettings.DataDir, "ezshell.log"), overwrite: true);
                Log.Info($"Migrated data from {oldDir}");
            }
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
}
