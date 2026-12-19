using System.Diagnostics;
using System.IO;
using EzShell.Core;

namespace EzShell.Tweaks;

public static class ExplorerRestart
{
    /// <summary>Kills Explorer in this session and makes sure the shell comes back. Never throws.</summary>
    public static void Restart()
    {
        // Two overlapping restarts (double click, Restore + Apply) would kill the freshly started shell.
        lock (Gate) RestartCore();
    }

    private static readonly object Gate = new();

    private static void RestartCore()
    {
        try
        {
            int session;
            using (var me = Process.GetCurrentProcess()) session = me.SessionId;
            var old = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try
                {
                    if (p.SessionId != session) continue;
                    old.Add(p.Id);
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception ex) { Log.Warn($"Could not stop explorer.exe {p.Id}: {ex.Message}"); }
                finally { p.Dispose(); }
            }

            // Windows normally relaunches the shell on its own; give it ~3 s.
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(200);
                if (HasNewExplorer(session, old))
                {
                    Log.Info(old.Count > 0
                        ? $"Explorer restarted: EzShell stopped {old.Count} explorer.exe process(es) and Windows started the shell again"
                        : "Explorer restart: no explorer.exe was running; Windows started the shell");
                    return;
                }
            }

            // Don't start a second shell: the old one may have survived (elevated, access denied) or
            // Windows may have relaunched it just now.
            // Check for the shell itself (its taskbar window), not just any explorer.exe: a separate folder-window
            // process can survive the kill, and counting it would leave the user with no taskbar.
            if (NativeMethods.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero || HasNewExplorer(session, old))
            {
                Log.Info("Explorer shell already running; not starting another");
                return;
            }

            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info(old.Count > 0
                ? $"Explorer restarted: EzShell stopped {old.Count} explorer.exe process(es) and started the shell itself (Windows didn't)"
                : "Explorer restart: no explorer.exe was running; EzShell started the shell");
        }
        catch (Exception ex)
        {
            Log.Error("Explorer restart failed", ex);
        }
    }

    private static bool HasNewExplorer(int session, HashSet<int> old)
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { if (p.SessionId == session && !old.Contains(p.Id)) return true; }
            catch { }
            finally { p.Dispose(); }
        }
        return false;
    }
}
