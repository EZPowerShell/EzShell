using System.IO;
using Microsoft.Win32;

namespace EzShell.Core;

/// <summary>Adds/removes EzShell from HKCU\...\Run.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EzShell";

    /// <summary>The user switched "Run at startup" (or is uninstalling). Returns false when Windows refused the change.</summary>
    public static bool Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled && Environment.ProcessPath is { } exe)
                key.SetValue(ValueName, $"\"{exe}\"");
            else if (key.GetValue(ValueName) != null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to update startup registration", ex);
            return false;
        }
    }

    /// <summary>At every start, with "Run at startup" on: writes the entry only when it wouldn't start the right copy.</summary>
    public static void Repair()
    {
        try
        {
            string? entry;
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                entry = key?.GetValue(ValueName) as string;
            if (Environment.ProcessPath is not { } exe || !NeedsRepair(entry, exe, Updater.IsInstalled, File.Exists)) return;
            Log.Info(entry == null ? "Adding the missing startup entry" : $"Repairing the startup entry (was {entry})");
            Set(true);
        }
        catch (Exception ex) { Log.Error("Checking the startup registration failed", ex); }
    }

    /// <summary>
    /// The entry is wrong when it is missing, its program is gone, or it starts another copy while this one is the
    /// installed one. A portable copy never takes the entry from another copy that still exists.
    /// </summary>
    internal static bool NeedsRepair(string? entry, string exe, bool installed, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(entry)) return true;
        entry = entry.Trim();
        int end = entry[0] == '"' ? entry.IndexOf('"', 1) : -1;
        string target = Environment.ExpandEnvironmentVariables(end > 0 ? entry[1..end] : entry.Trim('"'));
        if (string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) return false;
        return installed || !fileExists(target);
    }
}
