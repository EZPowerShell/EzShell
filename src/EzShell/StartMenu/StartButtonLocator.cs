using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;
using EzShell.Core;
using EzShell.Tweaks;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>
/// A taskbar window and the Start button rectangle on it (physical pixels). <see cref="BarRect"/> is the
/// taskbar's window rectangle when <see cref="StartRect"/> was measured, so the button can be followed when
/// the taskbar moves (auto-hide slides it in and out between refreshes). <see cref="StartRect"/> is empty while the
/// button has not been found yet (Explorer is still starting).
/// </summary>
internal readonly record struct TaskbarInfo(IntPtr Hwnd, RECT StartRect, bool IsPrimary, RECT BarRect);

/// <summary>What <see cref="StartButtonLocator.Classify"/> knows about a click on a taskbar.</summary>
internal enum StartHit
{
    /// <summary>Not the Start button (or not a taskbar): leave the click to Windows.</summary>
    No,
    /// <summary>On the Start button according to up-to-date data.</summary>
    Yes,
    /// <summary>
    /// On or next to where the Start button was, but the data may be stale (the taskbar changed since the last
    /// refresh, or the data is old), or anywhere on a taskbar whose Start button is not known yet: ask
    /// <see cref="StartButtonLocator.VerifyAsync"/> before deciding.
    /// </summary>
    Unsure,
}

/// <summary>
/// Finds the Start button on every taskbar via UI Automation. <see cref="HitTest"/> is called from the
/// mouse hook and must stay cheap.
/// <para>
/// Event driven, so it costs nothing while nothing changes: a hidden window on a small "taskbar watcher"
/// thread listens for WinEvents from the taskbar thread(s) (objects created/destroyed/moved on a taskbar),
/// the shell hook (app windows opening/closing, which move the Start button of a centred taskbar),
/// display/DPI/setting changes and Explorer restarts (TaskbarCreated). Each burst of events schedules one
/// UI Automation refresh on the thread pool (never on the watcher thread). The mouse hook also asks for a
/// refresh when the pointer reaches a taskbar and the data is a few seconds old, and a slow safety timer
/// (5 min) catches anything else.
/// </para>
/// </summary>
internal sealed class StartButtonLocator : IDisposable
{
    private const uint SafetyRefreshMs = 5 * 60 * 1000;
    private const uint DebounceMs = 300;           // after an event burst
    private const uint FollowUpMs = 1200;          // once more after taskbar button animations settle
    private const long MinEventRefreshGapMs = 1000; // event storms refresh at most about once a second
    private const long PointerRefreshAgeMs = 2000;  // pointer reached a taskbar: refresh data older than this
    private const uint FallbackPollMs = 3000;       // only if the watcher thread cannot start

    private const uint WM_APP_SCHEDULE = 0x8000 + 20; // WM_APP + 20; wParam = delay ms, lParam = 1: follow up
    private const uint WM_APP_REHOOK = 0x8000 + 21;
    private const uint WM_APP_ALIGNMENT = 0x8000 + 22; // TaskbarAl changed: re-find the Start button
    private const uint WM_APP_QUNS = 0x8000 + 23;      // pointer reached a taskbar: refresh the full-screen state
    private const uint WM_APP_LOCATED = 0x8000 + 24;   // refresh done; wParam = 1: a taskbar's Start button is missing
    private const uint RetryFirstMs = 1000;            // then 2, 4 and 8 s
    private const int MaxRetries = 4;
    private const uint AlignmentLateRefreshMs = 3000;  // the Start button slides to its new place
    private static readonly UIntPtr TimerAlignmentLate = new(4);
    private static readonly UIntPtr TimerDebounce = new(1);
    private static readonly UIntPtr TimerFollowUp = new(2);
    private static readonly UIntPtr TimerSafety = new(3);
    private static readonly UIntPtr TimerRetry = new(5);
    private const string WindowClass = "EzShell.TaskbarWatcher";

    private volatile TaskbarInfo[] _taskbars = Array.Empty<TaskbarInfo>();
    private readonly Dictionary<IntPtr, AutomationElement> _cache = new(); // only inside RefreshCore (_busy)
    private readonly object _gate = new();
    private int _busy;
    private int _again;
    private int _errors;
    private long _lastRefreshTick = long.MinValue / 2;
    private int _lastAlignment = -1;      // RefreshCore only
    private volatile int _alignment = -1; // copy of _lastAlignment for the hooks (no registry reads there)
    // Bumped for every event that may have moved a Start button; a refresh that started after it clears it.
    private int _eventSeq;
    private int _refreshedSeq;
    private volatile bool _dropCache;     // set from any thread, applied by RefreshCore

    // Last SHQueryUserNotificationState result (watcher thread writes, mouse hook reads) and when it was taken.
    private static volatile int s_quns;
    private static long s_qunsTick = long.MinValue / 2;
    private const long QunsMaxAgeMs = 15000;
    private volatile bool _running;

    // Watcher thread.
    private Thread? _thread;
    private uint _threadId;
    private volatile IntPtr _hwnd;
    private WinEventProc? _winEventProc;        // kept alive while the hooks exist
    private readonly List<IntPtr> _eventHooks = new(); // watcher thread only
    private IntPtr[] _hookedBars = Array.Empty<IntPtr>(); // watcher thread only
    private volatile IntPtr[] _hookedBarsShared = Array.Empty<IntPtr>();
    private uint _shellHookMsg;
    private uint _taskbarCreatedMsg;
    private bool _shellHookRegistered;
    private bool _debouncePending;
    private bool _retryPending;           // watcher thread only, like _retries
    private int _retries;                 // since the last taskbar event
    private Timer? _fallbackTimer;

    // Mouse hook thread only.
    private bool _pointerOnBar;

    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
            TaskbarAlignmentWatcher.Changed -= OnAlignmentChanged;
            TaskbarAlignmentWatcher.Changed += OnAlignmentChanged;
            try
            {
                var ready = new ManualResetEventSlim(false);
                bool ok = false;
                var t = new Thread(() => WatcherThread(ready, r => ok = r))
                {
                    IsBackground = true,
                    Name = "EzShell taskbar watcher",
                };
                t.Start();
                if (ready.Wait(3000) && ok) _thread = t;
                else
                {
                    Log.Warn("Taskbar watcher did not start; polling the Start button position instead");
                    _thread = t.IsAlive ? t : null; // a late start is stopped by Stop()
                    _fallbackTimer = new Timer(_ => QueueRefresh(), null, FallbackPollMs, FallbackPollMs);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Starting the taskbar watcher failed; polling instead", ex);
                _fallbackTimer ??= new Timer(_ => QueueRefresh(), null, FallbackPollMs, FallbackPollMs);
            }
        }
        QueueRefresh();
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            TaskbarAlignmentWatcher.Changed -= OnAlignmentChanged;
            try { _fallbackTimer?.Dispose(); } catch { }
            _fallbackTimer = null;
            var t = _thread;
            _thread = null;
            if (t == null) return;
            try
            {
                if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                if (!t.Join(2000)) Log.Warn("Taskbar watcher did not stop in time");
            }
            catch (Exception ex) { Log.Error("Stopping the taskbar watcher failed", ex); }
        }
    }

    public void Dispose() => Stop();

    /// <summary>Asks for a refresh soon (any thread).</summary>
    public void RefreshSoon() => Schedule(0, followUp: false);

    public TaskbarInfo[] Taskbars => _taskbars;

    /// <summary>
    /// Thread pool: TaskbarAl changed. Windows Settings changes it without a reliable WM_SETTINGCHANGE, and the
    /// cached UI Automation element can keep reporting the old position, so drop the cache and look again a few
    /// times while the Start button slides into place.
    /// </summary>
    private void OnAlignmentChanged(int value)
    {
        if (!_running) return;
        _dropCache = true;
        IntPtr h = _hwnd;
        if (h == IntPtr.Zero || !PostMessage(h, WM_APP_ALIGNMENT, IntPtr.Zero, IntPtr.Zero)) QueueRefresh();
    }

    /// <summary>
    /// Mouse hook thread, on pointer moves: when the pointer arrives on a taskbar and the Start button
    /// data is a few seconds old, refresh it before the user can click. Arithmetic only, no system calls
    /// except one PostMessage on arrival.
    /// </summary>
    public void NotePointer(POINT pt)
    {
        var bars = _taskbars;
        bool on = false;
        for (int i = 0; i < bars.Length; i++)
            if (bars[i].BarRect.Contains(pt)) { on = true; break; }
        if (on && !_pointerOnBar && _running)
        {
            // The full-screen state is read on the watcher thread (a shell call does not belong in the hook);
            // it is ready long before the click.
            IntPtr h = _hwnd;
            if (h != IntPtr.Zero) PostMessage(h, WM_APP_QUNS, IntPtr.Zero, IntPtr.Zero);
            if (Environment.TickCount64 - Interlocked.Read(ref _lastRefreshTick) > PointerRefreshAgeMs)
                Schedule(0, followUp: false);
        }
        _pointerOnBar = on;
    }

    /// <summary>True when the point is on a visible Start button that is not covered by a full-screen window.</summary>
    public bool HitTest(POINT pt) => Classify(pt) == StartHit.Yes;

    /// <summary>
    /// Mouse hook: is the point on a Start button? Window manager reads only. A centred taskbar's Start button
    /// slides whenever an app button comes or goes, and not every such change is announced (a UWP app such as
    /// Settings is only cloaked when closed, its window is destroyed much later), so a click on or next to the
    /// last known place is <see cref="StartHit.Unsure"/> while the data may be stale: the caller then holds the
    /// click and asks <see cref="VerifyAsync"/>.
    /// </summary>
    public StartHit Classify(POINT pt)
    {
        var bars = _taskbars;
        bool dirty = Volatile.Read(ref _eventSeq) != Volatile.Read(ref _refreshedSeq);
        bool old = Environment.TickCount64 - Interlocked.Read(ref _lastRefreshTick) > PointerRefreshAgeMs;
        bool centred = _alignment != 0; // unknown (-1) counts as centred, the Windows 11 default
        for (int i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            if (!IsWindowVisible(b.Hwnd) || !GetWindowRect(b.Hwnd, out var tr) || !tr.Contains(pt)) continue;
            // Translate by how far the taskbar moved since the last refresh (auto-hide reveal).
            int dx = tr.Left - b.BarRect.Left, dy = tr.Top - b.BarRect.Top;
            var s = new RECT(b.StartRect.Left + dx, b.StartRect.Top + dy, b.StartRect.Right + dx, b.StartRect.Bottom + dy);
            bool unknown = b.StartRect.IsEmpty; // not found yet: any click on this taskbar could be on it
            bool inside = !unknown && s.Contains(pt);
            bool near = !unknown && !inside && centred && (dirty || old) && IsNextTo(pt, s, tr);
            if (!unknown && !inside && !near) continue;
            if (IsFullScreenOver(pt, b.Hwnd) || IsCloaked(b.Hwnd)) continue; // cloaked: hidden for a full-screen app
            if (unknown || near) return StartHit.Unsure;
            return dirty && centred ? StartHit.Unsure : StartHit.Yes;
        }
        return StartHit.No;
    }

    /// <summary>TEMPORARY</summary>
    public string Describe(POINT pt)
    {
        string t = $"age {Environment.TickCount64 - Interlocked.Read(ref _lastRefreshTick)} ms, dirty {Volatile.Read(ref _eventSeq) != Volatile.Read(ref _refreshedSeq)}, alignment {_alignment}";
        foreach (var b in _taskbars)
        {
            GetWindowRect(b.Hwnd, out var tr);
            t += $"; bar now {tr.Left},{tr.Top},{tr.Right},{tr.Bottom} cached {b.BarRect.Left},{b.BarRect.Top},{b.BarRect.Right},{b.BarRect.Bottom} start {b.StartRect.Left},{b.StartRect.Top},{b.StartRect.Right},{b.StartRect.Bottom} full screen {IsFullScreenOver(pt, b.Hwnd)} cloaked {IsCloaked(b.Hwnd)}";
            IntPtr fg = GetForegroundWindow();
            TryGetMonitorInfo(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST), out var mi);
            t += $"; covered {IsCoveredInZOrder(b.Hwnd, mi.rcMonitor)}, front {GetClassName(fg)} below bar {IsBelow(fg, b.Hwnd)}, state {RecentNotificationState()}";
            int n = 0;
            for (IntPtr h = GetWindow(b.Hwnd, GW_HWNDPREV); h != IntPtr.Zero && n < 9999; h = GetWindow(h, GW_HWNDPREV), n++)
                if (IsWindowVisible(h) && GetWindowRect(h, out var r) && Covers(r, mi.rcMonitor))
                {
                    GetWindowThreadProcessId(h, out uint pid);
                    string name = "?"; try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
                    t += $"\n        above, step {n}: {name} {GetClassName(h)} ex {GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64():X} cloaked {IsCloaked(h)} iconic {IsIconic(h)} fg {h == fg}";
                }
            t += $"\n        {n} windows above the bar";
        }
        return t;
    }

    /// <summary>
    /// The point is where a Start button was last seen (following a taskbar that slid). For a click that UI
    /// Automation could not judge in time. Window manager reads only.
    /// </summary>
    public bool IsInLastKnownStart(POINT pt)
    {
        foreach (var b in _taskbars)
        {
            if (b.StartRect.IsEmpty || !GetWindowRect(b.Hwnd, out var tr) || !tr.Contains(pt)) continue;
            if (b.StartRect.Contains(new POINT(pt.X - (tr.Left - b.BarRect.Left), pt.Y - (tr.Top - b.BarRect.Top)))) return true;
        }
        return false;
    }

    /// <summary>Within about one button of the Start rectangle along the bar (where a slide can take it).</summary>
    private static bool IsNextTo(POINT pt, RECT s, RECT bar)
    {
        int reach = Math.Max(s.Width, s.Height);
        return bar.Width >= bar.Height
            ? pt.X >= s.Left - reach && pt.X < s.Right + reach
            : pt.Y >= s.Top - reach && pt.Y < s.Bottom + reach;
    }

    /// <summary>
    /// Asks UI Automation, on the thread pool, whether the Start button is under <paramref name="pt"/> right now,
    /// and calls <paramref name="done"/> (on that thread) with the answer. When the answer contradicts the cached
    /// rectangles, the cache is dropped and refreshed. Returns false if the question could not be queued.
    /// </summary>
    public bool VerifyAsync(POINT pt, Action<bool> done)
    {
        if (!_running) return false;
        try
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                bool start = false;
                try { start = IsStartButtonAt(pt); }
                catch (Exception ex)
                {
                    start = IsInLastKnownStart(pt);
                    if (_errors++ < 10) Log.Warn($"Checking the Start button under the pointer failed: {ex.Message}");
                }
                try { done(start); } catch { }
            }, null);
            return true;
        }
        catch { return false; }
    }

    private bool IsStartButtonAt(POINT pt)
    {
        var bars = _taskbars;
        var pids = new HashSet<int>();
        bool cachedInside = IsInLastKnownStart(pt);
        foreach (var b in bars)
        {
            if (GetWindowThreadProcessId(b.Hwnd, out uint pid) != 0) pids.Add((int)pid);
        }
        if (pids.Count == 0)
            foreach (var h in FindTaskbarWindows())
                if (GetWindowThreadProcessId(h, out uint pid) != 0) pids.Add((int)pid);

        bool start = IsStartElement(AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y)), pids);
        if (start != cachedInside)
        {
            // The cached rectangle (or the cached UI Automation element behind it) is out of date.
            _dropCache = true;
            RefreshSoon();
        }
        return start;
    }

    /// <summary>The element, or one of its few nearest ancestors, is a taskbar's Start button.</summary>
    private static bool IsStartElement(AutomationElement? el, HashSet<int>? taskbarPids)
    {
        var walker = TreeWalker.RawViewWalker;
        for (int depth = 0; el != null && depth < 4; depth++)
        {
            var cur = el.Current;
            if (taskbarPids != null && taskbarPids.Count > 0 && !taskbarPids.Contains(cur.ProcessId)) return false;
            if (cur.AutomationId == "StartButton") return true;
            if (cur.ControlType == ControlType.Button && cur.Name == "Start") return true;
            if (cur.NativeWindowHandle != 0) return false; // reached a window: not inside the Start button
            el = walker.GetParent(el);
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------
    // Watcher thread

    private void Schedule(uint delayMs, bool followUp)
    {
        IntPtr h = _hwnd;
        if (h != IntPtr.Zero)
        {
            try
            {
                if (PostMessage(h, WM_APP_SCHEDULE, new IntPtr(delayMs), new IntPtr(followUp ? 1 : 0))) return;
            }
            catch { }
        }
        if (_running) QueueRefresh();
    }

    private void WatcherThread(ManualResetEventSlim ready, Action<bool> setResult)
    {
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            _threadId = GetCurrentThreadId();
            IntPtr hInst = GetModuleHandle(null);
            s_owner = this;
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                hInstance = hInst,
                lpszClassName = WindowClass,
            };
            // A second registration (Start after Stop) fails with ERROR_CLASS_ALREADY_EXISTS, which is fine:
            // the class points at the static delegate, which lives as long as the process.
            if (RegisterClassEx(ref wc) == 0)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 1410) Log.Warn($"RegisterClassEx(taskbar watcher) failed: {err}");
            }
            // A hidden top-level window (not message-only): only those receive broadcasts such as
            // WM_SETTINGCHANGE, WM_DISPLAYCHANGE and TaskbarCreated, and shell hook messages.
            hwnd = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WindowClass, "EzShell taskbar watcher", WS_POPUP,
                                  0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                Log.Warn($"CreateWindowEx(taskbar watcher) failed: {Marshal.GetLastWin32Error()}");
                setResult(false);
                ready.Set();
                return;
            }
            _hwnd = hwnd;
            _shellHookMsg = RegisterWindowMessage("SHELLHOOK");
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
            _winEventProc = OnWinEvent;
            UpdateShellHook();
            Rehook();
            SetTimer(hwnd, TimerSafety, SafetyRefreshMs, IntPtr.Zero);
            setResult(true);
            ready.Set();

            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar watcher crashed", ex);
            try { ready.Set(); } catch { }
        }
        finally
        {
            try
            {
                Unhook();
                if (hwnd != IntPtr.Zero)
                {
                    KillTimer(hwnd, TimerSafety);
                    KillTimer(hwnd, TimerDebounce);
                    KillTimer(hwnd, TimerFollowUp);
                    KillTimer(hwnd, TimerAlignmentLate);
                    KillTimer(hwnd, TimerRetry);
                    if (_shellHookRegistered) DeregisterShellHookWindow(hwnd);
                    _shellHookRegistered = false;
                    _hwnd = IntPtr.Zero;
                    DestroyWindow(hwnd);
                }
            }
            catch { }
            _debouncePending = false;
            _retryPending = false;
            _retries = 0;
        }
    }

    // The window class is registered once per process with this static delegate (never collected).
    private static readonly WndProcDelegate s_wndProc = StaticWndProc;
    private static volatile StartButtonLocator? s_owner;

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var self = s_owner;
        try
        {
            if (self != null && self.HandleMessage(hwnd, msg, wParam, lParam, out IntPtr result)) return result;
        }
        catch (Exception ex) { if (self != null && self._errors++ < 10) Log.Error("Taskbar watcher message failed", ex); }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private bool HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (hwnd != _hwnd) return false;
        if (msg == WM_TIMER)
        {
            var id = (UIntPtr)(ulong)(long)wParam;
            if (id == TimerDebounce || id == TimerFollowUp)
            {
                KillTimer(hwnd, id);
                if (id == TimerDebounce) _debouncePending = false;
                QueueRefresh();
            }
            else if (id == TimerAlignmentLate)
            {
                KillTimer(hwnd, id);
                QueueRefresh();
            }
            else if (id == TimerRetry)
            {
                KillTimer(hwnd, id);
                _retryPending = false;
                _retries++;
                QueueRefresh();
            }
            else if (id == TimerSafety) QueueRefresh();
            return true;
        }
        if (msg == WM_APP_LOCATED)
        {
            // Explorer shows its taskbar before the Start button is in the UI Automation tree (sign-in, Explorer
            // restart) and announces nothing when it gets there. Look again a few times, then wait for an event.
            if (wParam == IntPtr.Zero)
            {
                if (_retryPending) KillTimer(hwnd, TimerRetry);
                _retryPending = false;
                _retries = 0;
            }
            else if (!_retryPending && _retries < MaxRetries)
            {
                _retryPending = true;
                SetTimer(hwnd, TimerRetry, RetryFirstMs << _retries, IntPtr.Zero);
            }
            return true;
        }
        if (msg == WM_APP_ALIGNMENT)
        {
            UpdateShellHook();
            ScheduleOnWatcher(DebounceMs, followUp: true);
            SetTimer(hwnd, TimerAlignmentLate, AlignmentLateRefreshMs, IntPtr.Zero);
            return true;
        }
        if (msg == WM_APP_QUNS)
        {
            UpdateNotificationState();
            return true;
        }
        if (msg == WM_APP_SCHEDULE)
        {
            ScheduleOnWatcher((uint)(long)wParam, lParam != IntPtr.Zero);
            return true;
        }
        if (msg == WM_APP_REHOOK)
        {
            Rehook();
            return true;
        }
        if (_shellHookMsg != 0 && msg == _shellHookMsg)
        {
            int code = (int)((long)wParam & 0x7FFF);
            if (code is HSHELL_WINDOWCREATED or HSHELL_WINDOWDESTROYED or HSHELL_WINDOWREPLACED)
                ScheduleOnWatcher(DebounceMs, followUp: true);
            return true;
        }
        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            // Explorer restarted: new taskbar windows on a new thread.
            Rehook();
            ScheduleOnWatcher(1000, followUp: true);
            return false;
        }
        if (msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED)
        {
            ScheduleOnWatcher(500, followUp: true);
            return false;
        }
        if (msg == WM_SETTINGCHANGE)
        {
            // Taskbar size changes, and alignment changes made by EzShell, are announced this way ("TraySettings").
            // Windows Settings does not reliably broadcast an alignment change: TaskbarAlignmentWatcher catches it.
            UpdateShellHook();
            ScheduleOnWatcher(500, followUp: true);
            return false;
        }
        return false;
    }

    /// <summary>Trailing debounce, but an event storm cannot postpone the refresh forever.</summary>
    private void ScheduleOnWatcher(uint delayMs, bool followUp)
    {
        IntPtr h = _hwnd;
        if (h == IntPtr.Zero) return;
        _retries = 0; // something happened: a Start button that was given up on may be there now
        Interlocked.Increment(ref _eventSeq); // until a refresh that starts after this, clicks near Start are verified
        if (followUp) SetTimer(h, TimerFollowUp, FollowUpMs, IntPtr.Zero);
        if (_debouncePending && delayMs > 0) return; // one is already on its way
        long sinceLast = Environment.TickCount64 - Interlocked.Read(ref _lastRefreshTick);
        if (delayMs > 0 && sinceLast < MinEventRefreshGapMs)
            delayMs = (uint)Math.Max(delayMs, MinEventRefreshGapMs - sinceLast);
        _debouncePending = true;
        SetTimer(h, TimerDebounce, Math.Max(delayMs, 10u), IntPtr.Zero);
    }

    /// <summary>The shell hook (app windows opening/closing) only matters for a centred taskbar.</summary>
    private void UpdateShellHook()
    {
        IntPtr h = _hwnd;
        if (h == IntPtr.Zero) return;
        bool want = ReadTaskbarAlignment() != 0;
        if (want == _shellHookRegistered) return;
        if (want) _shellHookRegistered = RegisterShellHookWindow(h);
        else { DeregisterShellHookWindow(h); _shellHookRegistered = false; }
    }

    /// <summary>(Re)installs the WinEvent hooks for the threads that own the taskbar windows.</summary>
    private void Rehook()
    {
        Unhook();
        if (_winEventProc == null) return;
        var bars = FindTaskbarWindows();
        var threads = new HashSet<(uint pid, uint tid)>();
        foreach (var b in bars)
        {
            uint tid = GetWindowThreadProcessId(b, out uint pid);
            if (tid != 0) threads.Add((pid, tid));
        }
        foreach (var (pid, tid) in threads)
        {
            IntPtr a = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_DESTROY, IntPtr.Zero, _winEventProc, pid, tid,
                                       WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            IntPtr l = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _winEventProc,
                                       pid, tid, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (a != IntPtr.Zero) _eventHooks.Add(a);
            if (l != IntPtr.Zero) _eventHooks.Add(l);
        }
        // A closed UWP app (Settings, Store, ...) is only cloaked; its window and the shell hook's
        // HSHELL_WINDOWDESTROYED come much later, yet its taskbar button goes at once and a centred Start button
        // slides. Cloak events are rare (virtual desktop switches send a burst, which is debounced).
        IntPtr c = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _winEventProc, 0, 0,
                                   WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (c != IntPtr.Zero) _eventHooks.Add(c);
        _hookedBars = bars.ToArray();
        _hookedBarsShared = _hookedBars;
    }

    private void Unhook()
    {
        foreach (var h in _eventHooks)
        {
            try { UnhookWinEvent(h); } catch { }
        }
        _eventHooks.Clear();
    }

    /// <summary>WinEvent callback (watcher thread, out of context): filter hard, then schedule.</summary>
    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (hwnd == IntPtr.Zero || idObject == OBJID_CURSOR || idObject == OBJID_CARET) return;
            if (eventType is EVENT_OBJECT_CLOAKED or EVENT_OBJECT_UNCLOAKED)
            {
                // Only app windows (the ones with taskbar buttons) on a centred taskbar matter.
                if (idObject != OBJID_WINDOW || idChild != 0 || _alignment == 0) return;
                if (GetAncestor(hwnd, GA_ROOT) != hwnd || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return;
                if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return;
                ScheduleOnWatcher(DebounceMs, followUp: true);
                return;
            }
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;
            IntPtr bar = IntPtr.Zero;
            foreach (var b in _hookedBars)
                if (b == root) { bar = b; break; }
            if (bar == IntPtr.Zero) return; // thumbnails, tooltips, flyouts of the taskbar thread

            if (eventType == EVENT_OBJECT_LOCATIONCHANGE && hwnd == bar && idObject == OBJID_WINDOW)
            {
                // The taskbar window itself moved. A pure move (auto-hide sliding in and out) is followed by
                // HitTest without UI Automation; only a size change (edge, DPI, resolution) needs a refresh.
                if (GetWindowRect(bar, out var r))
                    foreach (var t in _taskbars)
                        if (t.Hwnd == bar && t.BarRect.Width == r.Width && t.BarRect.Height == r.Height
                            && !t.StartRect.IsEmpty) return;
            }
            ScheduleOnWatcher(DebounceMs, followUp: eventType != EVENT_OBJECT_LOCATIONCHANGE);
        }
        catch (Exception ex)
        {
            if (_errors++ < 10) Log.Error("Taskbar event failed", ex);
        }
    }

    private static List<IntPtr> FindTaskbarWindows()
    {
        var list = new List<IntPtr>(4);
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) list.Add(tray);
        IntPtr sec = IntPtr.Zero;
        for (int guard = 0; guard < 16; guard++)
        {
            sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null);
            if (sec == IntPtr.Zero) break;
            list.Add(sec);
        }
        return list;
    }

    /// <summary>
    /// Taskbar info for the monitor that contains the point (a click on a Start button), or the primary taskbar.
    /// The menu is placed by its StartRect, so that one is never empty here: see <see cref="WithUsableRect"/>.
    /// </summary>
    public TaskbarInfo? FindFor(POINT? pt)
    {
        var bars = _taskbars;
        if (pt is POINT p)
        {
            IntPtr mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
            foreach (var b in bars)
                if (MonitorFromWindow(b.Hwnd, MONITOR_DEFAULTTONEAREST) == mon) return WithUsableRect(b, pt);
        }
        foreach (var b in bars)
            if (b.IsPrimary) return WithUsableRect(b, pt);
        return null;
    }

    /// <summary>
    /// While the Start button is not found yet, stands in a button-sized square: around the click that opened the menu
    /// (it was on the button), else at the start of the taskbar, where the menu opened in Windows 7.
    /// </summary>
    private static TaskbarInfo WithUsableRect(TaskbarInfo b, POINT? click)
    {
        if (!b.StartRect.IsEmpty) return b;
        if (!GetWindowRect(b.Hwnd, out var bar) || bar.IsEmpty) bar = b.BarRect;
        int side = Math.Max(1, Math.Min(bar.Width, bar.Height));
        int x = bar.Left, y = bar.Top;
        if (click is POINT p && bar.Contains(p))
        {
            x = Math.Clamp(p.X - side / 2, bar.Left, bar.Right - side);
            y = Math.Clamp(p.Y - side / 2, bar.Top, bar.Bottom - side);
        }
        return b with { StartRect = new RECT(x, y, x + side, y + side), BarRect = bar };
    }

    /// <summary>
    /// True when a full-screen window (game, video, presentation) covers the monitor that contains
    /// <paramref name="pt"/>, so a click there belongs to it and not to the taskbar under it. Window manager
    /// reads only (no window messages, no shell calls), so it is safe in the low-level mouse hook. Three signals:
    /// <list type="number">
    /// <item>Z-order: a window that covers the whole monitor sits above <paramref name="taskbar"/>. Windows lowers
    /// the taskbar under a full-screen window, so this works whichever window has focus (video on a second monitor
    /// while you work on the first, a browser's full-screen video) and needs no foreground or style guessing.</item>
    /// <item>Windows' own verdict (SHQueryUserNotificationState, refreshed when the pointer reaches a taskbar):
    /// exclusive Direct3D for the foreground window on this monitor.</item>
    /// <item>The foreground window covers the monitor and isn't known to be below the taskbar. An auto-hide taskbar
    /// slides in over a maximized window, title bar or not: then the click lands on the taskbar.</item>
    /// </list>
    /// </summary>
    internal static bool IsFullScreenOver(POINT pt, IntPtr taskbar)
    {
        IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (!TryGetMonitorInfo(mon, out var mi)) return false;
        var m = mi.rcMonitor;

        if (taskbar != IntPtr.Zero && IsCoveredInZOrder(taskbar, m)) return true;

        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == taskbar || IsShellSurface(GetClassName(fg))) return false;
        if (MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) != mon) return false;
        int quns = RecentNotificationState();
        if (quns == QUNS_RUNNING_D3D_FULL_SCREEN) return true;
        return GetWindowRect(fg, out var r) && Covers(r, m) && !IsBelow(fg, taskbar);
    }

    private const int MaxZOrderSteps = 4096; // a busy PC has several hundred top-level windows, most of them hidden

    /// <summary>The window is somewhere below the other one in z-order.</summary>
    private static bool IsBelow(IntPtr window, IntPtr other)
    {
        IntPtr h = GetWindow(window, GW_HWNDPREV);
        for (int i = 0; h != IntPtr.Zero && i < MaxZOrderSteps; i++, h = GetWindow(h, GW_HWNDPREV))
            if (h == other) return true;
        return false;
    }

    /// <summary>
    /// The taskbar at <paramref name="pt"/> is hidden (cloaked) or below a window that covers its whole monitor.
    /// The z-order part of <see cref="IsFullScreenOver"/> only, for input aimed at a taskbar that is shown (wheel
    /// volume).
    /// </summary>
    internal static bool IsTaskbarCovered(POINT pt, IntPtr taskbar)
    {
        if (IsCloaked(taskbar)) return true;
        IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        return TryGetMonitorInfo(mon, out var mi) && IsCoveredInZOrder(taskbar, mi.rcMonitor);
    }

    private static bool Covers(RECT r, RECT m) =>
        r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;

    /// <summary>
    /// Windows' own surfaces that cover the monitor without being full screen: the desktop (Progman/WorkerW, behind
    /// the taskbar), and Search, Start and the like. Those are bare CoreWindows, have the size of the monitor and stay
    /// above the taskbar, also after they closed; a Store app has an ApplicationFrameWindow around its own.
    /// </summary>
    private static bool IsShellSurface(string cls) =>
        cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow";

    private static readonly uint s_ownPid = (uint)Environment.ProcessId;

    /// <summary>
    /// Walks the windows above the taskbar in z-order (bounded) and looks for one that covers the whole monitor
    /// and takes clicks. Skipped: hidden, minimized and cloaked windows, click-through and layered overlays (FPS
    /// counters, recording/game-bar overlays), non-activatable windows, and Explorer's and EzShell's own windows,
    /// so shell surfaces that span the screen can never disable the Start button.
    /// </summary>
    private static bool IsCoveredInZOrder(IntPtr taskbar, RECT m)
    {
        GetWindowThreadProcessId(taskbar, out uint explorerPid);
        IntPtr h = GetWindow(taskbar, GW_HWNDPREV);
        for (int i = 0; h != IntPtr.Zero && i < MaxZOrderSteps; i++, h = GetWindow(h, GW_HWNDPREV))
        {
            if (!IsWindowVisible(h) || IsIconic(h)) continue;
            if (!GetWindowRect(h, out var r) || !Covers(r, m)) continue;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if ((ex & (WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE)) != 0) continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == explorerPid || pid == s_ownPid) continue;
            if (IsShellSurface(GetClassName(h))) continue;
            if (IsCloaked(h)) continue;
            return true;
        }
        return false;
    }

    /// <summary>The cached SHQueryUserNotificationState, or 0 when it is too old to trust.</summary>
    private static int RecentNotificationState() =>
        Environment.TickCount64 - Interlocked.Read(ref s_qunsTick) <= QunsMaxAgeMs ? s_quns : 0;

    /// <summary>Watcher thread: asks the shell whether a full-screen / presentation app is in front.</summary>
    private static void UpdateNotificationState()
    {
        try
        {
            if (SHQueryUserNotificationState(out int st) == 0)
            {
                s_quns = st;
                Interlocked.Exchange(ref s_qunsTick, Environment.TickCount64);
            }
        }
        catch { }
    }

    /// <summary>Runs a refresh on the thread pool; a request during a running refresh runs it again after.</summary>
    private void QueueRefresh()
    {
        if (!_running) return;
        try { ThreadPool.UnsafeQueueUserWorkItem(_ => RefreshWorker(), null); }
        catch (Exception ex) { if (_errors++ < 10) Log.Error("Queueing a Start button refresh failed", ex); }
    }

    private void RefreshWorker()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            Interlocked.Exchange(ref _again, 1);
            return;
        }
        try
        {
            do
            {
                Interlocked.Exchange(ref _again, 0);
                if (!_running) break;
                RefreshCore();
            } while (Volatile.Read(ref _again) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
        // A request that arrived between the last check and releasing _busy.
        if (Volatile.Read(ref _again) == 1 && _running) QueueRefresh();
    }

    private void RefreshCore()
    {
        try
        {
            int seq = Volatile.Read(ref _eventSeq);
            var list = new List<TaskbarInfo>();
            var seen = new HashSet<IntPtr>();
            var previous = _taskbars;
            bool missing = false;

            // The alignment changed (whatever changed it, even if no notification arrived): the cached UI
            // Automation element may still describe the old Start button, so look it up again.
            int alignment = ReadTaskbarAlignment();
            bool unnoticed = _lastAlignment != -1 && alignment != _lastAlignment && !_dropCache;
            if (_dropCache || unnoticed)
            {
                _dropCache = false;
                _cache.Clear();
                // Not announced by TaskbarAlignmentWatcher (yet): also update the shell hook and re-check later.
                if (unnoticed && _hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_ALIGNMENT, IntPtr.Zero, IntPtr.Zero);
            }
            _lastAlignment = alignment;
            _alignment = alignment;

            void Add(IntPtr hwnd, bool primary)
            {
                seen.Add(hwnd);
                if (TryLocate(hwnd, primary, out var r, out var bar)) { list.Add(new TaskbarInfo(hwnd, r, primary, bar)); return; }
                // UIA can fail transiently (or report an empty rect while the taskbar is auto-hidden):
                // keep the last good result for a taskbar that still exists instead of dropping it.
                if (IsWindow(hwnd) && IsWindowVisible(hwnd))
                    foreach (var p in previous)
                        if (p.Hwnd == hwnd && !p.StartRect.IsEmpty) { list.Add(p); return; }
                // Never found on this taskbar: list it without a Start rectangle, so clicks on it are checked
                // (Classify) instead of all going to Windows, and look again soon.
                missing = true;
                if (!bar.IsEmpty) list.Add(new TaskbarInfo(hwnd, default, primary, bar));
            }

            var bars = FindTaskbarWindows();
            for (int i = 0; i < bars.Count; i++)
                Add(bars[i], i == 0 && GetClassName(bars[i]) == "Shell_TrayWnd");

            foreach (var stale in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
                _cache.Remove(stale);

            _taskbars = list.ToArray();
            Interlocked.Exchange(ref _lastRefreshTick, Environment.TickCount64);
            Volatile.Write(ref _refreshedSeq, seq);
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_LOCATED, new IntPtr(missing ? 1 : 0), IntPtr.Zero);

            // A taskbar appeared or went away (monitor plugged in, Explorer restarted): follow its thread.
            var hooked = _hookedBarsShared;
            if (_hwnd != IntPtr.Zero && (hooked.Length != bars.Count || bars.Any(b => Array.IndexOf(hooked, b) < 0)))
                PostMessage(_hwnd, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            if (_errors++ < 10) Log.Error("Start button refresh failed", ex);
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
                bool cached = _cache.TryGetValue(taskbar, out var button);
                if (!cached || button == null)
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
                if (cached && attempt == 0 && !CachedElementStillThere(taskbar, rect))
                {
                    // A cached element can outlive the button it described (the taskbar re-created it) and keep
                    // reporting where it used to be: look the button up again.
                    _cache.Remove(taskbar);
                    continue;
                }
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

    /// <summary>
    /// Thread pool: the element found at the centre of a cached Start rectangle is still the Start button. Only
    /// checked where the point can be seen (the taskbar is not slid away and the point is on a monitor); otherwise
    /// assumed fine.
    /// </summary>
    private static bool CachedElementStillThere(IntPtr taskbar, RECT r)
    {
        try
        {
            var c = new POINT(r.Left + r.Width / 2, r.Top + r.Height / 2);
            if (!GetWindowRect(taskbar, out var tr) || !tr.Contains(c)) return true;
            if (MonitorFromPoint(c, MONITOR_DEFAULTTONULL) == IntPtr.Zero) return true;
            if (!IsBarOnScreen(taskbar, tr)) return true;
            GetWindowThreadProcessId(taskbar, out uint pid);
            var el = AutomationElement.FromPoint(new System.Windows.Point(c.X, c.Y));
            if (el == null) return true;
            // Something else on top (an app window, a flyout): says nothing about the cached element.
            if (el.Current.ProcessId != (int)pid) return true;
            return IsStartElement(el, null);
        }
        catch { return true; }
    }

    /// <summary>Most of the bar is on its monitor (an auto-hide taskbar that is slid away is not).</summary>
    private static bool IsBarOnScreen(IntPtr bar, RECT rect)
    {
        if (!TryGetMonitorInfo(MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST), out var mi)) return true;
        var m = mi.rcMonitor;
        int w = Math.Min(rect.Right, m.Right) - Math.Max(rect.Left, m.Left);
        int h = Math.Min(rect.Bottom, m.Bottom) - Math.Max(rect.Top, m.Top);
        if (w <= 0 || h <= 0) return false;
        return rect.Width >= rect.Height ? h * 10 >= rect.Height * 6 : w * 10 >= rect.Width * 6;
    }

    /// <summary>TaskbarAl: 0 = left, 1 = center (default on Windows 11 when the value is missing).</summary>
    public static int ReadTaskbarAlignment() => TaskbarAlignmentWatcher.Read();
}
