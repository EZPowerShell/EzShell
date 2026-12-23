using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>Items of the power button menu (PowerAction plus Switch user).</summary>
internal enum PowerItem { SwitchUser, SignOut, Lock, Restart, Sleep, Hibernate, ShutDown }

/// <summary>What this PC can do, as Windows reports it.</summary>
/// <param name="Sleep">Classic sleep (S1 to S3) or Modern Standby.</param>
/// <param name="Hibernate">Hibernation exists and is switched on.</param>
/// <param name="ModernStandby">Sleep means Modern Standby: Windows sleeps by turning the screen off.</param>
internal readonly record struct PowerSupport(bool Sleep, bool Hibernate, bool ModernStandby)
{
    // Byte offsets in SYSTEM_POWER_CAPABILITIES.
    private const int S1 = 3, S2 = 4, S3 = 5, S4 = 6, HiberFilePresent = 8, AoAc = 20, HiberFileType = 22;
    private const byte ReducedHiberFile = 1; // only large enough for Fast Startup
    public const int CapabilitiesSize = 76;

    /// <summary>Reads a SYSTEM_POWER_CAPABILITIES.</summary>
    public static PowerSupport From(ReadOnlySpan<byte> caps)
    {
        bool classic = caps[S1] != 0 || caps[S2] != 0 || caps[S3] != 0;
        bool standby = !classic && caps[AoAc] != 0;
        bool hibernate = caps[S4] != 0 && caps[HiberFilePresent] != 0 && caps[HiberFileType] != ReducedHiberFile;
        return new(classic || standby, hibernate, standby);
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
            Launcher.TellUser($"{Label(item)} didn't work.\n\n{ex.Message}");
        }
    }

    private static void Suspend(bool hibernate)
    {
        // Run off the UI thread: SetSuspendState blocks until the machine resumes.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (!hibernate && ReadSupport().ModernStandby)
                {
                    TurnScreenOff();
                    return;
                }
                EnableShutdownPrivilege();
                if (!SetSuspendState(hibernate, false, false))
                {
                    int error = Marshal.GetLastWin32Error();
                    Log.Warn($"SetSuspendState({hibernate}) failed: {error}");
                    // rundll32 powrprof.dll,SetSuspendState is not used for sleep: it hibernates when hibernation is on.
                    if (hibernate) RunShutdownExe("/h");
                    else Launcher.TellUser($"Windows couldn't put this PC to sleep.\n\n{new Win32Exception(error).Message} ({error})");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Suspend failed", ex);
                Launcher.TellUser($"{Label(hibernate ? PowerItem.Hibernate : PowerItem.Sleep)} didn't work.\n\n{ex.Message}");
            }
        });
    }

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
