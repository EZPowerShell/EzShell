using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using EzShell.Core;
using EzShell.StartMenu;

namespace EzShell.Tweaks;

/// <summary>
/// Hides the taskbar only while a maximized window is in front (AutoHideWhenMaximized), by switching Windows' own
/// auto-hide option on and off (ABM_SETSTATE).
/// <para>
/// That option belongs to the user, and Explorer saves it. So it is only touched when it is off, and
/// <see cref="MarkerPath"/> is written before it is switched on and removed once it is off again: whatever happens in
/// between (crash, power loss), the next start finds the file and puts the option back, even if the feature is off by then.
/// </para>
/// <para>
/// Event driven, no polling: foreground and minimize events, plus the location changes of the thread that owns the
/// front window. Everything runs on the UI thread except the calls into Explorer, which wait for it and so run on the
/// thread pool, one at a time. With the option off nothing is installed or running.
/// </para>
/// </summary>
public sealed class TaskbarAutoHide : IDisposable
{
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const int WM_QUERYENDSESSION = 0x0011;
    private const int WM_ENDSESSION = 0x0016;
    private const int SettleMs = 250;           // switching windows quickly must not make the taskbar flicker
    private const int ExplorerSettleMs = 1500;  // after an Explorer restart, a few times
    private const int ExplorerSettleRounds = 3;
    private const int RestoreTimeoutMs = 3000;

    /// <summary>How the front window relates to the taskbar.</summary>
    private enum Fit
    {
        Other,
        /// <summary>Not maximized but over the whole monitor: a game or video.</summary>
        FullScreen,
        /// <summary>Maximized on a monitor that has a taskbar.</summary>
        Maximized,
    }

    private static string MarkerPath => Path.Combine(AppSettings.DataDir, "taskbar-autohide.restore");

    /// <summary>One change of the taskbar state at a time, across instances and <see cref="RestoreIfNeeded"/>.</summary>
    private static readonly object StateGate = new();

    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _settle;
    private readonly NativeMethods.WinEventProc _winEventProc; // kept in a field so the GC can't collect the callback
    private IntPtr _foregroundHook, _minimizeHook, _locationHook;
    private uint _locationThread;
    private HwndSource? _msgWindow;
    private uint _taskbarCreated;
    private IntPtr _window;          // the app window in front, as far as this feature is concerned
    private Fit _fit;                // how it was placed at the last look
    private int _explorerRounds;
    private int _failures;           // in a row, to put the taskbar back
    private int _looks;              // at a Windows app that is still starting
    private volatile bool _sessionEnding;
    private bool _disposed;
    private volatile bool _hide;     // what the taskbar should do now; read by the worker

    public TaskbarAutoHide(AppSettings settings)
    {
        _settings = settings;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _winEventProc = OnWinEvent;
        _settle = new DispatcherTimer(DispatcherPriority.Background);
        _settle.Tick += (_, _) => Safe(OnSettled);
    }

    public void Start()
    {
        _settings.Saved -= OnSaved;
        _settings.Saved += OnSaved;
        Safe(Refresh);
    }

    private bool Wanted => !_disposed && _settings.Taskbar.AutoHideWhenMaximized;

    // Saved can be raised from any thread; hooks, timers and window handling belong to the UI thread.
    private void OnSaved(object? sender, EventArgs e)
    {
        if (_dispatcher.CheckAccess()) Safe(Refresh);
        else _dispatcher.BeginInvoke(new Action(() => Safe(Refresh)));
    }

    private void Refresh()
    {
        if (_disposed) return;
        if (Wanted)
        {
            if (_foregroundHook != IntPtr.Zero) return; // already watching; this save was about something else
            CreateMessageWindow();
            InstallHooks();
            Evaluate(force: true); // also puts back what a crash left behind when nothing is maximized
            return;
        }
        StopWatching();
        // Off before, and nothing to put back. The window is there for as long as a change can still be on its way.
        if (_msgWindow == null && !File.Exists(MarkerPath)) return;
        // Just turned off, or left over from a crash. Keep listening for a taskbar until it is put back. Also without
        // the file: a change that has just started writes it a moment later, and this one comes after it. When
        // nothing is left to put back, the window goes (see QueueApply).
        CreateMessageWindow();
        QueueApply(force: true);
    }

    private void StopWatching()
    {
        _settle.Stop();
        _explorerRounds = 0;
        RemoveHooks();
        _window = IntPtr.Zero;
        _fit = Fit.Other;
        _hide = false;
    }

    // ---- events -------------------------------------------------------------------------------------

    private void InstallHooks()
    {
        RemoveHooks(); // a first try may have installed only some of them
        _foregroundHook = Hook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, 0, 0);
        _minimizeHook = Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, 0, 0);
        if (_foregroundHook == IntPtr.Zero) Log.Warn("SetWinEventHook (auto-hide, foreground) failed");
    }

    private IntPtr Hook(uint min, uint max, uint pid, uint tid) =>
        NativeMethods.SetWinEventHook(min, max, IntPtr.Zero, _winEventProc, pid, tid, NativeMethods.WINEVENT_OUTOFCONTEXT);

    private void RemoveHooks()
    {
        foreach (var h in new[] { _foregroundHook, _minimizeHook, _locationHook })
            if (h != IntPtr.Zero) NativeMethods.UnhookWinEvent(h);
        _foregroundHook = _minimizeHook = _locationHook = IntPtr.Zero;
        _locationThread = 0;
    }

    /// <summary>Location changes come in floods, so only those of the front window's own thread are asked for.</summary>
    private void WatchLocationOf(IntPtr window)
    {
        uint pid = 0;
        uint tid = window == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(window, out pid);
        if (tid == _locationThread) return;
        if (_locationHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_locationHook);
        _locationHook = tid == 0 ? IntPtr.Zero
            : Hook(NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, pid, tid);
        _locationThread = _locationHook == IntPtr.Zero ? 0 : tid;
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!Wanted || _sessionEnding) return;
        if (evt == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE)
        {
            if (hwnd != _window || idObject != NativeMethods.OBJID_WINDOW || idChild != 0) return;
            // Only maximizing, restoring, full screen or changing monitor matters. Hiding the taskbar also resizes the maximized
            // window; reacting to that would go round in circles.
            if (FitOf(hwnd) == _fit) return;
        }
        Schedule(SettleMs);
    }

    private void Schedule(int delayMs)
    {
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(delayMs);
        _settle.Start();
    }

    private void OnSettled()
    {
        _settle.Stop();
        bool afterExplorer = _explorerRounds > 0;
        if (Wanted) Evaluate(force: afterExplorer);
        else if (File.Exists(MarkerPath)) QueueApply(force: true);
        if (afterExplorer && --_explorerRounds > 0) Schedule(ExplorerSettleMs);
    }

    /// <summary>
    /// A hidden top-level window (message-only windows don't get broadcasts) for "TaskbarCreated", which Explorer
    /// broadcasts after a restart, and for the end of the Windows session.
    /// </summary>
    private void CreateMessageWindow()
    {
        if (_msgWindow != null || _disposed) return;
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _msgWindow = new HwndSource(new HwndSourceParameters("EzShellTaskbarAutoHide")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
        });
        _msgWindow.AddHook(WndProc);
    }

    private void DestroyMessageWindow()
    {
        if (_msgWindow == null) return;
        var w = _msgWindow;
        _msgWindow = null;
        Safe(() => { w.RemoveHook(WndProc); w.Dispose(); });
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed) return IntPtr.Zero;
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // Explorer read its saved state again, which may be from before or after our last change.
            _explorerRounds = ExplorerSettleRounds;
            Schedule(ExplorerSettleMs);
        }
        else if (msg == WM_QUERYENDSESSION)
        {
            // Already here, because Explorer may be gone by the time the session really ends. The marker stays: if
            // Explorer doesn't get to save this, the next start puts it right.
            _sessionEnding = true;
            _settle.Stop();
            _hide = false;
            Safe(() => RestoreAndWait(keepMarker: true));
        }
        else if (msg == WM_ENDSESSION && wParam == IntPtr.Zero && _sessionEnding)
        {
            _sessionEnding = false; // another program cancelled it
            Safe(Refresh);
            if (Wanted) Safe(() => Evaluate(force: true));
        }
        return IntPtr.Zero;
    }

    // ---- which window counts ------------------------------------------------------------------------

    private void Evaluate(bool force)
    {
        if (!Wanted || _sessionEnding) return;
        IntPtr fg = Native.GetForegroundWindow();
        IntPtr root = fg == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(fg, Native.GA_ROOTOWNER);
        // A dialog stands for the app window it belongs to; some frameworks own their windows by a hidden one, though.
        IntPtr app = root != IntPtr.Zero && Native.IsWindowVisible(root) ? root : fg;
        // The Start menu, a tray flyout or Alt+Tab in front of a maximized app is no reason to bring the taskbar back:
        // stay with the app window below for as long as it is there.
        if (app != IntPtr.Zero && !IsPassing(fg) && !IsPassing(app)) _window = app;

        WatchLocationOf(_window); // before looking, so a change right after the look is not missed
        _fit = FitOf(_window);
        bool? settings = _fit == Fit.Maximized ? IsWindowsSettings(_window) : false;
        if (settings == null && !force && ++_looks <= 40) // 10 seconds: a slow PC takes a while
        {
            Schedule(SettleMs);
            return;
        }
        _looks = 0;
        // A full-screen window covers the taskbar anyway; changing it underneath would only resize other windows.
        bool hide = (_fit == Fit.Maximized && settings != true) || (_fit == Fit.FullScreen && _hide);
        if (hide == _hide && !force) return;
        _hide = hide;
        QueueApply(force);
    }

    /// <summary>Shell and helper windows that come to the front for a moment without being "the app in front".</summary>
    private static bool IsPassing(IntPtr hwnd)
    {
        if ((Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOOLWINDOW) != 0) return true;
        string cls = Native.GetClassName(hwnd);
        // Windows' Start, Search and notification flyouts. App windows of this kind sit in an ApplicationFrameWindow.
        if (cls == "Windows.UI.Core.CoreWindow") return true;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        // EzShell's own Start menu is owned by a hidden window, unlike its settings window.
        if (pid == (uint)Environment.ProcessId) return Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero;
        // Of the Explorer process that runs the taskbar, only folder windows and the desktop are places to be in;
        // the rest is the taskbar itself, its flyouts, Alt+Tab and Task View.
        IntPtr tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(tray, out uint shellPid);
        return pid == shellPid && cls is not ("CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW");
    }

    /// <summary>
    /// Windows' Settings app has a switch for the option this class changes. With that window in front the option must
    /// be what the user chose: EzShell's "on" would look like theirs, and turning it on themselves would not last.
    /// Null while an app is still starting, when its frame is empty.
    /// </summary>
    private static bool? IsWindowsSettings(IntPtr hwnd)
    {
        if (Native.GetClassName(hwnd) != "ApplicationFrameWindow") return false;
        IntPtr content = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
        if (content == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(content, out uint pid);
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; } // it just ended
    }

    private static Fit FitOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) || Native.IsCloaked(hwnd)) return Fit.Other;
        IntPtr monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        if (Native.IsZoomed(hwnd))
        {
            // Windows shows taskbars on the primary monitor only, or on all of them. Asking where the taskbar windows
            // are would be wrong while they are hidden: they are then mostly on the monitor next door.
            return NativeMethods.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null) != IntPtr.Zero
                || monitor == Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY)
                ? Fit.Maximized : Fit.Other;
        }
        if (Native.GetClassName(hwnd) is "Progman" or "WorkerW") return Fit.Other; // the desktop
        return Native.GetWindowRect(hwnd, out var r) && Native.TryGetMonitorInfo(monitor, out var mi)
            && r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
            && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom
            ? Fit.FullScreen : Fit.Other;
    }

    // ---- the taskbar state --------------------------------------------------------------------------

    /// <summary>Brings the taskbar in line with <see cref="_hide"/> on the thread pool.</summary>
    private void QueueApply(bool force)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool done = true;
            try
            {
                lock (StateGate)
                {
                    // Read here, not when queued: of several queued changes only the last one counts.
                    if (_hide) Hide(force);
                    else done = Restore(keepMarker: _sessionEnding);
                }
            }
            catch (Exception ex) { Log.Error("Changing the taskbar's auto-hide state failed", ex); }
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                if (done) _failures = 0;
                else if (!_sessionEnding && ++_failures <= 5)
                {
                    _explorerRounds = Math.Max(_explorerRounds, 1); // makes the next look apply the state again
                    Schedule(ExplorerSettleMs);
                }
                // The option is off and all is put back: nothing left to listen for.
                if (!Wanted && !File.Exists(MarkerPath)) DestroyMessageWindow();
            }));
        });
    }

    /// <summary>Under <see cref="StateGate"/>.</summary>
    private static void Hide(bool force)
    {
        IntPtr tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return; // TaskbarCreated will bring us back
        int state = GetState();
        if (File.Exists(MarkerPath))
        {
            // Ours already; only an Explorer restart (or a restart of EzShell after a crash) can have undone it.
            if (force && (state & NativeMethods.ABS_AUTOHIDE) == 0) SetAutoHide(tray, true);
            return;
        }
        if ((state & NativeMethods.ABS_AUTOHIDE) != 0) return; // the user's own setting: nothing to do
        // Without the marker a crash would leave the user's option changed, so a failed write stops here.
        Directory.CreateDirectory(AppSettings.DataDir);
        File.WriteAllText(MarkerPath, $"EzShell switched the taskbar's auto-hide option on. State before: {state}");
        if (!SetAutoHide(tray, true)) Log.Warn("Windows did not hide the taskbar for a maximized window");
    }

    /// <summary>
    /// Under <see cref="StateGate"/>: switches auto-hide off again if EzShell had switched it on (it never does when the
    /// user has it on). The marker is only removed once Windows confirms. False: it didn't, and nothing will report when
    /// it would.
    /// </summary>
    private static bool Restore(bool keepMarker)
    {
        if (!File.Exists(MarkerPath)) return true;
        IntPtr tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return true; // no taskbar to ask; the marker stays until TaskbarCreated or the next start
        if ((GetState() & NativeMethods.ABS_AUTOHIDE) != 0 && !SetAutoHide(tray, false))
        {
            Log.Warn("Windows did not switch the taskbar's auto-hide option back off; trying again later");
            return false;
        }
        if (!keepMarker) File.Delete(MarkerPath);
        return true;
    }

    /// <summary>
    /// Puts the taskbar's auto-hide option back if EzShell changed it and could not undo that itself (crash).
    /// For --restore; does nothing otherwise. Never throws. False when it is still changed.
    /// </summary>
    internal static bool RestoreIfNeeded()
    {
        RestoreAndWait(keepMarker: false);
        return !File.Exists(MarkerPath);
    }

    /// <summary>Waits for the result, but not forever for an Explorer that hangs.</summary>
    private static void RestoreAndWait(bool keepMarker)
    {
        try
        {
            var work = Task.Run(() => { lock (StateGate) Restore(keepMarker); });
            if (!work.Wait(RestoreTimeoutMs)) Log.Warn("Putting the taskbar's auto-hide option back took too long");
        }
        catch (Exception ex) { Log.Error("Putting the taskbar's auto-hide option back failed", ex); }
    }

    private static NativeMethods.APPBARDATA NewAppBarData(IntPtr tray) =>
        new() { cbSize = (uint)Marshal.SizeOf<NativeMethods.APPBARDATA>(), hWnd = tray };

    private static int GetState()
    {
        var d = NewAppBarData(IntPtr.Zero);
        return (int)NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETSTATE, ref d);
    }

    /// <summary>ABM_SETSTATE always reports success, so the state is read back. True when it took effect.</summary>
    private static bool SetAutoHide(IntPtr tray, bool on)
    {
        var d = NewAppBarData(tray);
        // Always on top is how the taskbar always is since Windows 7, although ABM_GETSTATE no longer says so.
        d.lParam = new IntPtr(NativeMethods.ABS_ALWAYSONTOP | (on ? NativeMethods.ABS_AUTOHIDE : 0));
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETSTATE, ref d);
        for (int i = 0; i < 5; i++)
        {
            if (((GetState() & NativeMethods.ABS_AUTOHIDE) != 0) == on) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    private static void Safe(Action a)
    {
        try { a(); } catch (Exception ex) { Log.Error("TaskbarAutoHide error", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Saved -= OnSaved;
        Safe(StopWatching); // also makes a change that is still queued a restore
        Safe(DestroyMessageWindow);
        RestoreAndWait(keepMarker: _sessionEnding);
    }
}
