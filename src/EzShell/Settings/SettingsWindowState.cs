using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using EzShell.Core;

namespace EzShell.Settings;

/// <summary>
/// The settings window's own size, position and last page, kept in settings-window.json next to
/// settings.json (not in AppSettings: it is UI state, not a setting). Stored in physical pixels via
/// Get/SetWindowPlacement so it round-trips across DPI changes; a position that is no longer on any
/// monitor is ignored.
/// </summary>
internal sealed class SettingsWindowState
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public bool Maximized { get; set; }
    public int Page { get; set; }

    private static string FilePath => Path.Combine(AppSettings.DataDir, "settings-window.json");

    public static SettingsWindowState? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<SettingsWindowState>(File.ReadAllText(FilePath));
        }
        catch (Exception ex) { Log.Warn("Settings window state unreadable: " + ex.Message); return null; }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) { Log.Warn("Couldn't save settings window state: " + ex.Message); }
    }

    /// <summary>Reads the window's normal (restored) rectangle; null if the window has no handle.</summary>
    public static SettingsWindowState? Capture(IntPtr hwnd, int page)
    {
        if (hwnd == IntPtr.Zero) return null;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return null;
        var r = wp.rcNormalPosition;
        if (r.Right - r.Left < 100 || r.Bottom - r.Top < 100) return null;
        return new SettingsWindowState
        {
            Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom,
            Maximized = wp.showCmd == SW_SHOWMAXIMIZED, Page = page,
        };
    }

    /// <summary>
    /// Moves the (not yet visible) window to the saved rectangle, if at least its top edge is on a monitor.
    /// Returns true when the placement was applied.
    /// </summary>
    public bool TryApply(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || Right - Left < 100 || Bottom - Top < 100) return false;
            // The title bar strip must be on a connected monitor, so the window can always be dragged back.
            var titleBar = new RECT { Left = Left + 40, Top = Top, Right = Math.Max(Left + 41, Right - 40), Bottom = Top + 30 };
            if (MonitorFromRect(ref titleBar, MONITOR_DEFAULTTONULL) == IntPtr.Zero) return false;
            var wp = new WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<WINDOWPLACEMENT>(),
                showCmd = SW_HIDE, // the window isn't shown yet; WPF shows it right after
                rcNormalPosition = new RECT { Left = Left, Top = Top, Right = Right, Bottom = Bottom },
                ptMinPosition = new POINT { X = -1, Y = -1 },
                ptMaxPosition = new POINT { X = -1, Y = -1 },
            };
            return SetWindowPlacement(hwnd, ref wp);
        }
        catch (Exception ex) { Log.Warn("Restoring settings window position failed: " + ex.Message); return false; }
    }

    private const int SW_HIDE = 0;
    private const int SW_SHOWMAXIMIZED = 3;
    private const uint MONITOR_DEFAULTTONULL = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);
}

/// <summary>DWM calls used by the settings window (Mica backdrop, dark title bar).</summary>
internal static class SettingsDwm
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
}
