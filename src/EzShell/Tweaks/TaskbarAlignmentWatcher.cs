using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using EzShell.Core;

namespace EzShell.Tweaks;

/// <summary>
/// Watches TaskbarAl (HKCU\...\Explorer\Advanced) and reports changes, whoever makes them: Windows Settings
/// (which does not reliably broadcast WM_SETTINGCHANGE), EzShell itself, or a script. Event driven
/// (RegNotifyChangeKeyValue + a thread-pool wait), so it costs nothing while nothing changes. Starts on the
/// first subscription and then lives as long as the process.
/// </summary>
internal static class TaskbarAlignmentWatcher
{
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const int REG_NOTIFY_CHANGE_LAST_SET = 0x00000004;
    private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000; // Windows 8+: the registration outlives the calling thread

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle hKey, [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        int dwNotifyFilter, SafeWaitHandle hEvent, [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);

    private static readonly object Gate = new();
    private static RegistryKey? s_key;
    private static AutoResetEvent? s_event;
    private static RegisteredWaitHandle? s_wait;
    private static Action<int>? s_changed;
    private static int s_last = -1;
    private static bool s_failed;

    /// <summary>Raised on a thread-pool thread with the new TaskbarAl value (0 = left, 1 = centre).</summary>
    public static event Action<int> Changed
    {
        add { lock (Gate) { s_changed += value; EnsureStarted(); } }
        remove { lock (Gate) s_changed -= value; }
    }

    /// <summary>TaskbarAl: 0 = left, 1 = centre (the Windows 11 default when the value is missing).</summary>
    public static int Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Adv);
            if (key?.GetValue("TaskbarAl") is int v) return v;
        }
        catch { }
        return 1;
    }

    private static void EnsureStarted()
    {
        if (s_key != null || s_failed) return;
        try
        {
            s_key = Registry.CurrentUser.OpenSubKey(Adv, writable: false); // KEY_READ includes KEY_NOTIFY
            if (s_key == null) { s_failed = true; Log.Warn("Taskbar alignment watcher: Explorer\\Advanced key missing"); return; }
            s_event = new AutoResetEvent(false);
            s_last = Read();
            if (!Arm())
            {
                s_failed = true;
                s_key.Dispose(); s_key = null;
                return;
            }
            s_wait = ThreadPool.RegisterWaitForSingleObject(s_event, OnSignaled, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            s_failed = true;
            Log.Error("Starting the taskbar alignment watcher failed", ex);
        }
    }

    private static bool Arm()
    {
        int rc = RegNotifyChangeKeyValue(s_key!.Handle, false, REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                                         s_event!.SafeWaitHandle, true);
        if (rc != 0) Log.Warn($"RegNotifyChangeKeyValue(Explorer\\Advanced) failed: {rc}");
        return rc == 0;
    }

    private static void OnSignaled(object? state, bool timedOut)
    {
        Action<int>? handlers;
        int now;
        lock (Gate)
        {
            if (s_key == null) return;
            // Re-arm before reading, so a change made right now is not missed. Explorer writes other values of
            // this key now and then; those only cost one value read here.
            try
            {
                if (!Arm())
                {
                    s_failed = true;
                    try { s_wait?.Unregister(null); } catch { }
                    s_wait = null;
                    s_key.Dispose(); s_key = null;
                    return;
                }
            }
            catch (Exception ex) { Log.Error("Re-arming the taskbar alignment watcher failed", ex); return; }
            now = Read();
            if (now == s_last) return;
            s_last = now;
            handlers = s_changed;
        }
        Log.Info($"TaskbarAl changed to {now}");
        if (handlers == null) return;
        foreach (Action<int> h in handlers.GetInvocationList())
        {
            try { h(now); }
            catch (Exception ex) { Log.Error("Taskbar alignment change handler failed", ex); }
        }
    }
}
