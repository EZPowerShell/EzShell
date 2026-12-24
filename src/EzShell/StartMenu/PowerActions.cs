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

/// <summary>What this PC can do, as Windows reports it.</summary>
/// <param name="Sleep">Classic sleep (S1 to S3) or Modern Standby.</param>
/// <param name="Hibernate">Hibernation exists and is switched on.</param>
/// <param name="ModernStandby">Sleep means Modern Standby: Windows sleeps by turning the screen off.</param>
/// <param name="FastStartup">Shutting down can save the system state, so the next start is faster.</param>
internal readonly record struct PowerSupport(bool Sleep, bool Hibernate, bool ModernStandby, bool FastStartup = false)
{
    // Byte offsets in SYSTEM_POWER_CAPABILITIES.
    private const int S1 = 3, S2 = 4, S3 = 5, S4 = 6, HiberFilePresent = 8, Hiberboot = 18, AoAc = 20, HiberFileType = 22;
    private const byte ReducedHiberFile = 1; // only large enough for Fast Startup
    public const int CapabilitiesSize = 76;

    /// <summary>Reads a SYSTEM_POWER_CAPABILITIES.</summary>
    public static PowerSupport From(ReadOnlySpan<byte> caps)
    {
        bool classic = caps[S1] != 0 || caps[S2] != 0 || caps[S3] != 0;
        bool standby = !classic && caps[AoAc] != 0;
        bool hibernate = caps[S4] != 0 && caps[HiberFilePresent] != 0 && caps[HiberFileType] != ReducedHiberFile;
        return new(classic || standby, hibernate, standby, caps[Hiberboot] != 0);
    }

    public bool Offers(PowerItem item) => item switch
    {
        PowerItem.Sleep => Sleep,
        PowerItem.Hibernate => Hibernate,
        _ => true,
    };

    /// <summary>The power button's action: the saved choice, or Shut down where this PC can't do it.</summary>
    public PowerItem ButtonItem(PowerItem saved) => Offers(saved) ? saved : PowerItem.ShutDown;
}

/// <summary>Shut down / restart / sleep etc. Nothing here requires elevation.</summary>
internal static class PowerActions
{
    private const int WM_SYSCOMMAND = 0x0112;
    private static readonly IntPtr SC_MONITORPOWER = new(0xF170);

    public static readonly PowerItem[] MenuOrder =
    {
        PowerItem.SwitchUser, PowerItem.SignOut, PowerItem.Lock,
        PowerItem.Restart, PowerItem.Sleep, PowerItem.Hibernate, PowerItem.ShutDown,
    };

    /// <summary>Asks Windows each time (cheap): hibernation can be switched on or off while EzShell runs.</summary>
    public static PowerSupport ReadSupport()
    {
        try
        {
            var caps = new byte[PowerSupport.CapabilitiesSize];
            if (GetPwrCapabilities(caps)) return PowerSupport.From(caps);
            Log.Warn("GetPwrCapabilities failed; offering every power action");
        }
        catch (Exception ex) { Log.Error("Reading the power capabilities failed; offering every power action", ex); }
        return new(Sleep: true, Hibernate: true, ModernStandby: false);
    }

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

    /// <summary>Runs it in the background (Windows only answers some requests after the PC woke up). A failure is shown.</summary>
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
            Launcher.TellUser($"{FailureText(item)}\n\n{error}");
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

    /// <summary>Returns null when Windows accepted the request, else why not.</summary>
    private static string? RunCore(PowerItem item)
    {
        switch (item)
        {
            case PowerItem.ShutDown:
                // Without /hybrid, shutdown.exe always shuts down fully, even with Fast Startup on.
                return FastStartupOn() && RunShutdownExe("/s /hybrid /t 0") == null ? null : RunShutdownExe("/s /t 0");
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
                if (ReadSupport().ModernStandby)
                {
                    TurnScreenOff();
                    return null;
                }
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

    /// <summary>"Turn on fast startup" is on, and Windows can do it right now (hibernation, group policy).</summary>
    private static bool FastStartupOn()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            return key?.GetValue("HiberbootEnabled") is 1 && ReadSupport().FastStartup;
        }
        catch (Exception ex)
        {
            Log.Warn($"Reading the fast startup setting failed: {ex.Message}");
            return false;
        }
    }

    private static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    /// <summary>
    /// Sleep on a Modern Standby PC. SetSuspendState only knows the classic sleep states and fails there; the PC
    /// enters standby when its screen turns off. Not on the UI thread: this waits.
    /// </summary>
    private static void TurnScreenOff()
    {
        Thread.Sleep(500); // the hand is still on the mouse: movement right after the click would wake the screen again
        // The request goes through a window of our own. Broadcasting it would wait for every window on the desktop.
        var window = new System.Windows.Forms.NativeWindow();
        window.CreateHandle(new System.Windows.Forms.CreateParams());
        try
        {
            var off = System.Windows.Forms.Message.Create(window.Handle, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
            window.DefWndProc(ref off);
        }
        finally { window.DestroyHandle(); }
    }

    /// <summary>Returns null when shutdown.exe accepted the request, else why not.</summary>
    private static string? RunShutdownExe(string args)
    {
        // Full path: CreateProcess would otherwise look in the app and current directories first.
        string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
        // It answers at once. One that takes longer is busy carrying out the request (/h waits for the PC to wake up).
        if (p == null || !p.WaitForExit(10_000) || p.ExitCode == 0) return null;
        Log.Warn($"shutdown.exe {args} failed: {p.ExitCode}");
        return new Win32Exception(p.ExitCode).Message; // its exit code is a Windows error number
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
