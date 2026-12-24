using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>Starts programs, documents, shell locations and URIs.</summary>
internal static class Launcher
{
    private const int ErrorCancelled = 1223, ErrorNoAssociation = 1155;

    /// <summary>Full path: a bare "explorer.exe" is searched in the current directory first.</summary>
    private static string ExplorerExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static bool Launch(AppEntry entry, bool runAsAdmin = false) =>
        Launch(entry.Path, entry.Arguments, runAsAdmin, entry.Name,
            // A typed command starts where a command prompt would, not in the program's own folder.
            entry.Kind == AppKind.Command ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null);

    /// <param name="name">What the error message calls it (default: the target).</param>
    public static bool Launch(string target, string? arguments = null, bool runAsAdmin = false, string? name = null,
                              string? workingDirectory = null)
    {
        ShellEnvironment.Refresh();
        try
        {
            ProcessStartInfo psi;
            if (target.StartsWith(AppIndex.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase) && !runAsAdmin)
            {
                psi = new ProcessStartInfo(ExplorerExe, Quote(target)) { UseShellExecute = true };
            }
            else
            {
                psi = new ProcessStartInfo(target) { UseShellExecute = true };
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
            }
            using var _ = Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false; // the user declined UAC
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNoAssociation && !runAsAdmin)
        {
            LetUserPickProgram(target, name);
            return false;
        }
        catch (Exception ex)
        {
            Log.Error($"Launching '{LogName(target)}' failed: {Reason(ex)}");
            TellUser(L.F("{0} couldn't be opened.\n\n{1}", name ?? LogName(target), Reason(ex)));
            return false;
        }
    }

    /// <summary>
    /// No program is set for files like this one: Windows asks which to use, as in File Explorer. On its own thread,
    /// because the call can last as long as the question is open.
    /// </summary>
    private static void LetUserPickProgram(string file, string? name) => OnOwnThread(() =>
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, ErrorDialog = true });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is ErrorCancelled or ErrorNoAssociation) { } // no program picked
        catch (Exception ex)
        {
            Log.Error($"Asking for a program for '{LogName(file)}' failed: {Reason(ex)}");
            TellUser(L.F("{0} couldn't be opened.\n\n{1}", name ?? LogName(file), Reason(ex)));
        }
    });

    /// <summary>Shell calls need a single-threaded apartment.</summary>
    internal static void OnOwnThread(Action action)
    {
        var thread = new Thread(() => action()) { IsBackground = true, Name = "EzShell open" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// A target as it may appear in the log, which people attach to bug reports: only the scheme of a link, because
    /// the rest can be private (search-ms: carries the text typed in the search box, web links can carry tokens).
    /// </summary>
    internal static string LogName(string target)
    {
        int colon = target.IndexOf(':');
        return colon > 1 && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? target[..(colon + 1)] : target;
    }

    /// <summary>Windows' own text for the error: .NET's message for a failed start repeats the whole target.</summary>
    private static string Reason(Exception ex) =>
        ex is Win32Exception w ? $"{new Win32Exception(w.NativeErrorCode).Message} ({w.NativeErrorCode})" : ex.Message;

    /// <summary>
    /// Shows an error message without waiting for it, on its own thread: the menu and the Win key must keep working
    /// while it is open.
    /// </summary>
    public static void TellUser(string text)
    {
        var thread = new Thread(() =>
        {
            try { Native.MessageBox(IntPtr.Zero, text, "EzShell", Native.MB_ICONWARNING | Native.MB_SETFOREGROUND); }
            catch (Exception ex) { Log.Error("Showing a message failed", ex); }
        }) { IsBackground = true, Name = "EzShell.Message" };
        thread.Start();
    }

    /// <summary>Runs explorer.exe with the given argument (shell: locations, CLSIDs, folders).</summary>
    public static void Explorer(string argument)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(ExplorerExe, argument) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"explorer.exe {argument} failed", ex);
            TellUser(L.F("Explorer couldn't be opened.\n\n{0}", Reason(ex)));
        }
    }

    public static void OpenFolder(string path) => Explorer(Quote(path));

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
        Launch("search-ms:query=" + Uri.EscapeDataString(text), name: L.T("The search in File Explorer"));
    }

    private static string Quote(string s) => s.Contains(' ') || s.Contains(',') ? "\"" + s + "\"" : s;
}
