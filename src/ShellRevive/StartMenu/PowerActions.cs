using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ShellRevive.Core;
using static ShellRevive.StartMenu.Native;

namespace ShellRevive.StartMenu;

/// <summary>Items of the power button menu (PowerAction plus Switch user).</summary>
internal enum PowerItem { SwitchUser, SignOut, Lock, Restart, Sleep, Hibernate, ShutDown }

/// <summary>Shut down / restart / sleep etc. Nothing here requires elevation.</summary>
internal static class PowerActions
{
    public static readonly PowerItem[] MenuOrder =
    {
        PowerItem.SwitchUser, PowerItem.SignOut, PowerItem.Lock,
        PowerItem.Restart, PowerItem.Sleep, PowerItem.Hibernate, PowerItem.ShutDown,
    };

    public static PowerItem From(PowerAction a) => a switch
    {
        PowerAction.Restart => PowerItem.Restart,
        PowerAction.Sleep => PowerItem.Sleep,
        PowerAction.Hibernate => PowerItem.Hibernate,
        PowerAction.SignOut => PowerItem.SignOut,
        PowerAction.Lock => PowerItem.Lock,
        _ => PowerItem.ShutDown,
    };

    public static string Label(PowerItem item) => item switch
    {
        PowerItem.SwitchUser => "Switch user",
        PowerItem.SignOut => "Sign out",
        PowerItem.Lock => "Lock",
        PowerItem.Restart => "Restart",
        PowerItem.Sleep => "Sleep",
        PowerItem.Hibernate => "Hibernate",
        _ => "Shut down",
    };

    public static void Run(PowerItem item)
    {
        Log.Info($"Power action: {item}");
        try
        {
            switch (item)
            {
                case PowerItem.ShutDown:
                    RunShutdownExe("/s /t 0");
                    break;
                case PowerItem.Restart:
                    RunShutdownExe("/r /t 0");
                    break;
                case PowerItem.SignOut:
                    if (!ExitWindowsEx(EWX_LOGOFF, SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED))
                        RunShutdownExe("/l");
                    break;
                case PowerItem.Lock:
                    if (!LockWorkStation()) Log.Warn($"LockWorkStation failed: {Marshal.GetLastWin32Error()}");
                    break;
                case PowerItem.SwitchUser:
                    // Disconnecting the session shows the sign-in screen where another user can be picked.
                    if (!WTSDisconnectSession(IntPtr.Zero, WTS_CURRENT_SESSION, false))
                    {
                        Log.Warn($"WTSDisconnectSession failed: {Marshal.GetLastWin32Error()}; locking instead");
                        LockWorkStation();
                    }
                    break;
                case PowerItem.Sleep:
                    Suspend(false);
                    break;
                case PowerItem.Hibernate:
                    Suspend(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Power action {item} failed", ex);
        }
    }

    private static void Suspend(bool hibernate)
    {
        // Run off the UI thread: SetSuspendState blocks until the machine resumes.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                EnableShutdownPrivilege();
                if (!SetSuspendState(hibernate, false, false))
                {
                    Log.Warn($"SetSuspendState({hibernate}) failed: {Marshal.GetLastWin32Error()}");
                    // rundll32 powrprof.dll,SetSuspendState is not used for sleep: it hibernates when hibernation is on.
                    if (hibernate) RunShutdownExe("/h");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Suspend failed", ex);
            }
        });
    }

    private static void RunShutdownExe(string args)
    {
        // Full path: CreateProcess would otherwise look in the app and current directories first.
        string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        using var _ = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
    }

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token)) return;
        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out LUID luid)) return;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
