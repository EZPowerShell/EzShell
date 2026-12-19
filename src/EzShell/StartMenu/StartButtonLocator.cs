using System.Windows.Automation;
using Microsoft.Win32;
using EzShell.Core;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>
/// A taskbar window and the Start button rectangle on it (physical pixels). <see cref="BarRect"/> is the
/// taskbar's window rectangle when <see cref="StartRect"/> was measured, so the button can be followed when
/// the taskbar moves (auto-hide slides it in and out between refreshes).
/// </summary>
internal readonly record struct TaskbarInfo(IntPtr Hwnd, RECT StartRect, bool IsPrimary, RECT BarRect);

/// <summary>
/// Finds the Start button on every taskbar via UI Automation and keeps the rectangles fresh on a
/// background timer. <see cref="HitTest"/> is called from the mouse hook and must stay cheap.
/// </summary>
internal sealed class StartButtonLocator : IDisposable
{
    private const int RefreshMs = 2000;

    private volatile TaskbarInfo[] _taskbars = Array.Empty<TaskbarInfo>();
    private readonly Dictionary<IntPtr, AutomationElement> _cache = new();
    private Timer? _timer;
    private int _busy;
    private int _errors;

    public void Start()
    {
        if (_timer != null) return;
        _timer = new Timer(_ => Refresh(), null, 0, RefreshMs);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => Stop();

    public void RefreshSoon() => ThreadPool.QueueUserWorkItem(_ => Refresh());

    public TaskbarInfo[] Taskbars => _taskbars;

    /// <summary>True when the point is on a visible Start button that is not covered by a full-screen window.</summary>
    public bool HitTest(POINT pt)
    {
        var bars = _taskbars;
        for (int i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            if (!IsWindowVisible(b.Hwnd) || !GetWindowRect(b.Hwnd, out var tr) || !tr.Contains(pt)) continue;
            // Translate by how far the taskbar moved since the last refresh (auto-hide reveal).
            int dx = tr.Left - b.BarRect.Left, dy = tr.Top - b.BarRect.Top;
            var s = b.StartRect;
            if (!new RECT(s.Left + dx, s.Top + dy, s.Right + dx, s.Bottom + dy).Contains(pt)) continue;
            if (IsFullScreenForegroundOn(pt, b.Hwnd)) continue;
            return true;
        }
        return false;
    }

    /// <summary>Taskbar info for the monitor that contains the point, or the primary taskbar.</summary>
    public TaskbarInfo? FindFor(POINT? pt)
    {
        var bars = _taskbars;
        if (pt is POINT p)
        {
            IntPtr mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
            foreach (var b in bars)
                if (MonitorFromWindow(b.Hwnd, MONITOR_DEFAULTTONEAREST) == mon) return b;
        }
        foreach (var b in bars)
            if (b.IsPrimary) return b;
        return null;
    }

    /// <summary>
    /// True when the foreground window covers the whole monitor that contains <paramref name="pt"/> (a game,
    /// video player, presentation). Cheap: no window messages, so it is safe in the low-level mouse hook.
    /// </summary>
    internal static bool IsFullScreenForegroundOn(POINT pt, IntPtr taskbar)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == taskbar) return false;
        if (!GetWindowRect(fg, out var r)) return false;
        IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (!TryGetMonitorInfo(mon, out var mi)) return false;
        var m = mi.rcMonitor;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;
        // A maximized window covers the whole monitor when the taskbar auto-hides; it is not full screen.
        // A maximized window with a caption isn't full screen (it can cover an auto-hidden taskbar's monitor).
        // Captionless maximized windows are how many players and games go full screen: keep treating those as such.
        if (IsZoomed(fg) && (GetWindowLongPtr(fg, GWL_STYLE).ToInt64() & WS_CAPTION) == WS_CAPTION) return false;
        // The desktop (Progman/WorkerW) covers the monitor too but is behind the taskbar.
        string cls = GetClassName(fg);
        return cls != "Progman" && cls != "WorkerW" && cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd";
    }

    private void Refresh()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var list = new List<TaskbarInfo>();
            var seen = new HashSet<IntPtr>();
            var previous = _taskbars;

            void Add(IntPtr hwnd, bool primary)
            {
                seen.Add(hwnd);
                if (TryLocate(hwnd, primary, out var r, out var bar)) { list.Add(new TaskbarInfo(hwnd, r, primary, bar)); return; }
                // UIA can fail transiently (or report an empty rect while the taskbar is auto-hidden):
                // keep the last good result for a taskbar that still exists instead of dropping it.
                if (IsWindow(hwnd) && IsWindowVisible(hwnd))
                    foreach (var p in previous)
                        if (p.Hwnd == hwnd) { list.Add(p); break; }
            }

            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) Add(tray, true);

            IntPtr sec = IntPtr.Zero;
            for (int guard = 0; guard < 16; guard++)
            {
                sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null);
                if (sec == IntPtr.Zero) break;
                Add(sec, false);
            }

            foreach (var stale in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
                _cache.Remove(stale);

            _taskbars = list.ToArray();
        }
        catch (Exception ex)
        {
            if (_errors++ < 10) Log.Error("Start button refresh failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private bool TryLocate(IntPtr taskbar, bool primary, out RECT rect, out RECT tr)
    {
        rect = default;
        tr = default;
        if (!IsWindowVisible(taskbar) || !GetWindowRect(taskbar, out tr) || tr.IsEmpty) return false;

        if (TryUia(taskbar, out rect))
        {
            // Re-read so BarRect and StartRect describe the same moment (the taskbar may be sliding).
            if (GetWindowRect(taskbar, out var now) && !now.IsEmpty) tr = now;
            return true;
        }

        // Fallback: the leftmost part of a left-aligned horizontal taskbar.
        if (ReadTaskbarAlignment() == 0 && tr.Width > tr.Height)
        {
            uint dpi = 96;
            try { dpi = GetDpiForWindow(taskbar); } catch { }
            if (dpi == 0) dpi = 96;
            int w = (int)Math.Round(48 * dpi / 96.0);
            rect = new RECT(tr.Left, tr.Top, tr.Left + w, tr.Bottom);
            return true;
        }
        return false;
    }

    private bool TryUia(IntPtr taskbar, out RECT rect)
    {
        rect = default;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (!_cache.TryGetValue(taskbar, out var button))
                {
                    var root = AutomationElement.FromHandle(taskbar);
                    button = root.FindFirst(TreeScope.Descendants,
                                 new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"))
                             ?? root.FindFirst(TreeScope.Descendants, new AndCondition(
                                 new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                                 new PropertyCondition(AutomationElement.NameProperty, "Start")));
                    if (button == null) return false;
                    _cache[taskbar] = button;
                }

                var b = button.Current.BoundingRectangle;
                if (b.IsEmpty || b.Width < 4 || b.Height < 4 || double.IsInfinity(b.Width))
                {
                    _cache.Remove(taskbar);
                    return false;
                }
                rect = new RECT((int)Math.Floor(b.Left), (int)Math.Floor(b.Top), (int)Math.Ceiling(b.Right), (int)Math.Ceiling(b.Bottom));
                return true;
            }
            catch (Exception ex)
            {
                // Stale element (Explorer restarted) or UIA hiccup: drop the cache and retry once.
                _cache.Remove(taskbar);
                if (attempt == 1 && _errors++ < 10) Log.Warn($"UI Automation lookup of the Start button failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        return false;
    }

    /// <summary>TaskbarAl: 0 = left, 1 = center (default on Windows 11 when the value is missing).</summary>
    public static int ReadTaskbarAlignment()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            if (key?.GetValue("TaskbarAl") is int v) return v;
        }
        catch { }
        return 1;
    }
}
