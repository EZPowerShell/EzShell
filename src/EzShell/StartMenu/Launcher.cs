using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Starts programs, documents, shell locations and URIs. Everything runs on a background thread: a slow network
/// target or a User Account Control prompt must not freeze the menu. The returned task says whether it started.
/// </summary>
internal static class Launcher
{
    private const int ErrorCancelled = 1223;
    private const uint ASFW_ANY = 0xFFFFFFFF;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    /// <summary>Full path: a bare "explorer.exe" is searched in the current directory first.</summary>
    private static string ExplorerExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static Task<bool> Launch(AppEntry entry, bool runAsAdmin = false) =>
        Launch(entry.Path, entry.Arguments, runAsAdmin,
               // A typed command starts where a command prompt would, not in the program's own folder.
               entry.Kind == AppKind.Command ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null);

    public static Task<bool> Launch(string target, string? arguments = null, bool runAsAdmin = false, string? workingDirectory = null) =>
        Start(target, () =>
        {
            if (target.StartsWith(AppIndex.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase) && !runAsAdmin)
                return new ProcessStartInfo(ExplorerExe, Quote(target));

            var psi = new ProcessStartInfo(target);
            if (!string.IsNullOrEmpty(arguments)) psi.Arguments = arguments;
            if (runAsAdmin) psi.Verb = "runas";
            try
            {
                if (workingDirectory != null)
                    psi.WorkingDirectory = workingDirectory;
                else if (Path.IsPathRooted(target) && File.Exists(target) && !target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    psi.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
            }
            catch { }
            return psi;
        });

    /// <summary>Opens a file with the given program (from its recent files).</summary>
    public static Task<bool> OpenWith(string? program, string file) =>
        program == null ? Launch(file) : Launch(program, "\"" + file + "\"");

    /// <summary>Runs explorer.exe with the given argument (shell: locations, CLSIDs, folders).</summary>
    public static Task<bool> Explorer(string argument) =>
        Start("explorer.exe " + argument, () => new ProcessStartInfo(ExplorerExe, argument));

    private static Task<bool> Start(string what, Func<ProcessStartInfo> describe)
    {
        // The menu has the foreground now but usually closes before the program shows a window: pass it on.
        AllowSetForegroundWindow(ASFW_ANY);
        return StaThread.Run(() =>
        {
            try
            {
                EnvironmentRefresh.ApplyIfStale();
                var psi = describe();
                psi.UseShellExecute = true;
                psi.ErrorDialog = true; // Windows explains what is wrong (missing shortcut target, no program for this file...)
                using var _ = Process.Start(psi);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return false; // the user declined UAC
            }
            catch (Exception ex)
            {
                Log.Error($"Launching '{what}' failed", ex);
                return false;
            }
        }, "EzShell launch");
    }

    public static Task<bool> OpenFolder(string path) => Explorer(Quote(path));

    /// <summary>Opens the folder containing the item and selects it.</summary>
    public static void OpenFileLocation(string path)
    {
        if (path.StartsWith(AppIndex.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Explorer("shell:AppsFolder");
            return;
        }
        if (File.Exists(path) || Directory.Exists(path))
            Explorer("/select," + Quote(path));
        else
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) OpenFolder(dir);
        }
    }

    public static void SearchInExplorer(string text)
    {
        Launch("search-ms:query=" + Uri.EscapeDataString(text));
    }

    private static string Quote(string s) => s.Contains(' ') || s.Contains(',') ? "\"" + s + "\"" : s;
}
