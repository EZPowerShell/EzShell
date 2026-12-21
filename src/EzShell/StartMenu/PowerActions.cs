using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using EzShell.Core;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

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
        PowerItem.SwitchUser => L.T("Switch user"),
        PowerItem.SignOut => L.T("Sign out"),
        PowerItem.Lock => L.T("Lock"),
        PowerItem.Restart => L.T("Restart"),
        PowerItem.Sleep => L.T("Sleep"),
        PowerItem.Hibernate => L.T("Hibernate"),
        _ => L.T("Shut down"),
    };

    private const int CapsMaxAgeMs = 30_000; // hibernation can be switched on or off while EzShell runs
    private static readonly object s_capsGate = new();
    private static SYSTEM_POWER_CAPABILITIES? s_caps;
    private static long s_capsTick = long.MinValue / 2;

    /// <summary>
    /// False when this PC can't do it (sleep or hibernation switched off or not supported), so menus can leave it out.
    /// Cheap enough to ask for every menu. True when Windows doesn't say: better an item that reports an error than a
    /// missing one.
    /// </summary>
    public static bool IsAvailable(PowerItem item)
    {
        if (item is not (PowerItem.Sleep or PowerItem.Hibernate)) return true;
        if (Capabilities() is not { } c) return true;
        return item == PowerItem.Sleep
            ? c.AoAc != 0 || c.SystemS1 != 0 || c.SystemS2 != 0 || c.SystemS3 != 0
            : c.SystemS4 != 0 && c.HiberFilePresent != 0;
    }

    /// <summary>What Windows says this PC can do, or null when it can't be read.</summary>
    private static SYSTEM_POWER_CAPABILITIES? Capabilities()
    {
        lock (s_capsGate)
        {
            long now = Environment.TickCount64;
            if (now - s_capsTick < CapsMaxAgeMs) return s_caps;
            s_capsTick = now;
            try
            {
                if (GetPwrCapabilities(out var c)) s_caps = c;
                else { s_caps = null; Log.Warn($"GetPwrCapabilities failed: {Marshal.GetLastWin32Error()}"); }
            }
            catch (Exception ex) { s_caps = null; Log.Error("Reading the power capabilities failed", ex); }
            return s_caps;
        }
    }

    /// <summary>Runs the action in the background (some calls only return after the PC woke up). A failure is shown.</summary>
    public static void Run(PowerItem item)
    {
        Log.Info($"Power action: {item}");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string? error;
            try { error = RunCore(item); }
            catch (Exception ex)
            {
                Log.Error($"Power action {item} failed", ex);
                error = ex.Message;
            }
            if (error == null) return;
            Log.Warn($"Power action {item} failed: {error}");
            // No owner window: the menu that started this is closed by now, so ask for the foreground.
            try { MessageBox(IntPtr.Zero, $"{FailureText(item)}\n\n{error}", "EzShell", MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST); }
            catch (Exception ex) { Log.Error("Showing a power action failure failed", ex); }
        });
    }

    private static string FailureText(PowerItem item) => item switch
    {
        PowerItem.SwitchUser => L.T("Windows couldn't switch users."),
        PowerItem.SignOut => L.T("Windows couldn't sign you out."),
        PowerItem.Lock => L.T("Windows couldn't lock this PC."),
        PowerItem.Restart => L.T("Windows couldn't restart this PC."),
        PowerItem.Sleep => L.T("Windows couldn't put this PC to sleep."),
        PowerItem.Hibernate => L.T("Windows couldn't hibernate this PC."),
        _ => L.T("Windows couldn't shut down this PC."),
    };

    /// <summary>Returns null when Windows accepted the action, else why not.</summary>
    private static string? RunCore(PowerItem item)
    {
        switch (item)
        {
            case PowerItem.ShutDown:
                // Without /hybrid, shutdown.exe always does a full shutdown, even with Fast Startup on.
                if (FastStartupOn() && RunShutdownExe("/s /hybrid /t 0") == null) return null;
                return RunShutdownExe("/s /t 0");
            case PowerItem.Restart:
                return RunShutdownExe("/r /t 0");
            case PowerItem.SignOut:
                return ExitWindowsEx(EWX_LOGOFF, SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED) ? null : RunShutdownExe("/l");
            case PowerItem.Lock:
                return LockWorkStation() ? null : LastError();
            case PowerItem.SwitchUser:
                // Disconnecting the session shows the sign-in screen where another user can be picked.
                if (WTSDisconnectSession(IntPtr.Zero, WTS_CURRENT_SESSION, false)) return null;
                Log.Warn($"WTSDisconnectSession failed: {Marshal.GetLastWin32Error()}; locking instead");
                return LockWorkStation() ? null : LastError();
            case PowerItem.Sleep:
                if (Capabilities() is { AoAc: not 0 }) return EnterModernStandby();
                EnableShutdownPrivilege();
                // rundll32 powrprof.dll,SetSuspendState is no way out here: it hibernates when hibernation is on.
                return SetSuspendState(false, false, false) ? null : LastError();
            case PowerItem.Hibernate:
                EnableShutdownPrivilege();
                if (SetSuspendState(true, false, false)) return null;
                Log.Warn($"SetSuspendState(hibernate) failed: {Marshal.GetLastWin32Error()}; trying shutdown /h");
                return RunShutdownExe("/h");
        }
        return null;
    }

    /// <summary>
    /// Modern Standby PCs have no sleep state to switch to (SetSuspendState fails with ERROR_NOT_SUPPORTED); they go
    /// to standby by themselves when the display turns off. The documented request for that needs no elevation, but
    /// goes through a window procedure, hence the short-lived hidden window.
    /// </summary>
    private static string? EnterModernStandby()
    {
        // Let go of the mouse button or Enter key that chose Sleep first: input turns the display right back on.
        Thread.Sleep(700);
        IntPtr hwnd = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "Static", null, WS_POPUP,
                                     0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return LastError();
        try { DefWindowProc(hwnd, WM_SYSCOMMAND, new IntPtr(SC_MONITORPOWER), new IntPtr(2)); } // 2 = off
        finally { DestroyWindow(hwnd); }
        return null;
    }

    /// <summary>
    /// "Turn on fast startup" is on (HiberbootEnabled) and possible right now; Windows' own answer to the second part
    /// also covers hibernation being off and group policy.
    /// </summary>
    private static bool FastStartupOn()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            if (key?.GetValue("HiberbootEnabled") is not 1) return false;
            return Capabilities() is not { } c || c.Hiberboot != 0;
        }
        catch (Exception ex)
        {
            Log.Warn($"Reading the fast startup setting failed: {ex.Message}");
            return false;
        }
    }

    private static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    /// <summary>Runs shutdown.exe and waits for its answer. Returns null when it accepted the request, else why not.</summary>
    private static string? RunShutdownExe(string args)
    {
        // Full path: CreateProcess would otherwise look in the app and current directories first.
        string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
        // It returns at once; one that takes longer is busy carrying out the request (shutdown /h waits for the wake-up).
        if (p == null || !p.WaitForExit(10_000) || p.ExitCode == 0) return null;
        Log.Warn($"shutdown.exe {args} failed: {p.ExitCode}");
        return new Win32Exception(p.ExitCode).Message; // its exit code is the Win32 error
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
