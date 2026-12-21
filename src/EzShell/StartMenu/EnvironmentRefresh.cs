using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Programs inherit EzShell's environment, which Windows fixes when EzShell starts. Explorer rebuilds its own
/// when an installer changes PATH and broadcasts it; without doing the same, a program started from the menu
/// would not see the change until EzShell restarts.
/// </summary>
internal static class EnvironmentRefresh
{
    private const uint TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008;

    private static int s_stale;
    /// <summary>Names set by the last refresh: one missing from the next block was deleted by the user.</summary>
    private static HashSet<string>? s_applied;
    private static readonly object Gate = new();

    /// <summary>Windows announced an environment change (WM_SETTINGCHANGE "Environment").</summary>
    public static void MarkStale() => Interlocked.Exchange(ref s_stale, 1);

    /// <summary>Call before starting a program. Does nothing unless a change was announced.</summary>
    public static void ApplyIfStale()
    {
        if (Interlocked.Exchange(ref s_stale, 0) == 0) return;
        lock (Gate)
        {
            try
            {
                if (ReadUserEnvironment() is not { Count: > 0 } fresh) return;
                foreach (var (name, value) in fresh)
                    if (Environment.GetEnvironmentVariable(name) != value) Environment.SetEnvironmentVariable(name, value);
                if (s_applied != null)
                    foreach (var name in s_applied)
                        if (!fresh.ContainsKey(name)) Environment.SetEnvironmentVariable(name, null);
                s_applied = new HashSet<string>(fresh.Keys, StringComparer.OrdinalIgnoreCase);
                Log.Info("Environment variables refreshed");
            }
            catch (Exception ex) { Log.Warn($"Refreshing environment variables failed: {ex.Message}"); }
        }
    }

    private static Dictionary<string, string>? ReadUserEnvironment()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE, out IntPtr token)) return null;
        IntPtr block = IntPtr.Zero;
        try
        {
            return CreateEnvironmentBlock(out block, token, false) ? Parse(ReadBlock(block)) : null;
        }
        finally
        {
            if (block != IntPtr.Zero) DestroyEnvironmentBlock(block);
            CloseHandle(token);
        }
    }

    /// <summary>"NAME=value" strings, each ended by a null, with an empty one at the end.</summary>
    private static IEnumerable<string> ReadBlock(IntPtr block)
    {
        for (IntPtr p = block; ;)
        {
            string entry = Marshal.PtrToStringUni(p) ?? "";
            if (entry.Length == 0) yield break;
            yield return entry;
            p += (entry.Length + 1) * sizeof(char);
        }
    }

    internal static Dictionary<string, string> Parse(IEnumerable<string> entries)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            // From index 1: hidden per-drive entries look like "=C:=C:\path" and are not real variables.
            int eq = entry.IndexOf('=', 1);
            if (entry[0] != '=' && eq > 0) result[entry[..eq]] = entry[(eq + 1)..];
        }
        return result;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);
}
