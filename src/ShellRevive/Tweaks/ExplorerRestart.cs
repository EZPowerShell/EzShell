using System.Diagnostics;
using System.IO;
using ShellRevive.Core;

namespace ShellRevive.Tweaks;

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
            int session = Process.GetCurrentProcess().SessionId;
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
                if (HasNewExplorer(session, old)) { Log.Info("Explorer restarted by Windows"); return; }
            }

            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info("Explorer started manually");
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
