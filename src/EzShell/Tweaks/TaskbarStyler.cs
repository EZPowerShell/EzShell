using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using EzShell.Core;

namespace EzShell.Tweaks;

/// <summary>
/// EXPERIMENTAL. Applies a composition accent (transparent/blur/acrylic/opaque) to the taskbar windows.
/// Explorer resets the accent now and then, so it is re-applied on events (no polling): taskbar window
/// show/move/reorder (WinEvent hook limited to Explorer's taskbar thread), foreground changes, TaskbarCreated,
/// and theme/colour/setting/display broadcasts. A slow 10 s fallback timer only runs while a style is active.
/// While Appearance is Default (or Tweaks / the Taskbar category are off) nothing is installed or running.
/// <para>
/// Windows 11 22H2 (from the February 2023 "Moment 2" update, 22621.1344) and later draw the taskbar background
/// inside the taskbar's XAML island, on top of whatever accent the Shell_TrayWnd window has, so the accent is
/// invisible there. Clearing that XAML brush needs code injected into Explorer (what TranslucentTB does), which
/// EzShell deliberately doesn't do. On such a taskbar the style is applied once (harmless), logged, reported in
/// <see cref="StatusText"/> as not supported, and no hooks or timers are kept running; only the hidden broadcast
/// window stays, so an Explorer restart (e.g. into ExplorerPatcher's Windows 10 taskbar) is noticed.
/// </para>
/// </summary>
public sealed class TaskbarStyler : IDisposable
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_GRADIENT = 1;
    private const int ACCENT_ENABLE_TRANSPARENTGRADIENT = 2;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_THEMECHANGED = 0x031A;
    private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;

    private static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(10);
    private const int MinGapMs = 250; // at most ~4 re-applications per second, even in an event burst

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _fallback;
    private readonly NativeMethods.WinEventProc _winEventProc; // kept in a field so the GC can't collect the callback
    private readonly List<IntPtr> _handles = new(2);
    // Two taskbar hooks (SHOW..REORDER and LOCATIONCHANGE alone): one SHOW..LOCATIONCHANGE range would also
    // deliver focus / selection / state / name / value events, each a cross-process callback.
    private IntPtr _taskbarHook, _taskbarMoveHook, _foregroundHook;
    private IntPtr _accentBuffer;
    private bool _active;
    private bool _disposed;
    private HwndSource? _msgWindow;
    private uint _taskbarCreated;
    private int _burstLeft;
    private long _lastApplyTick;
    private bool _overdrawn;      // the taskbar's XAML draws its own background over the accent (see class summary)
    private string? _lastLogged;  // last apply summary written to the log; repeats aren't logged again
    private int _silentApplies;   // re-applications since then that gave the same result

    /// <summary>
    /// A user-facing note about the style, or null when there is nothing to say (style off, or applied normally
    /// and nothing to report). Set on the UI thread; <see cref="StatusChanged"/> is raised there too.
    /// </summary>
    public static string? StatusText { get; private set; }
    public static event Action? StatusChanged;

    private static void SetStatus(string? text)
    {
        if (text == StatusText) return;
        StatusText = text;
        try { StatusChanged?.Invoke(); } catch (Exception ex) { Log.Error("TaskbarStyler status handler failed", ex); }
    }

    public TaskbarStyler(AppSettings settings)
    {
        _settings = settings;
        _winEventProc = OnWinEvent;
        _debounce = new DispatcherTimer(DispatcherPriority.Background);
        _debounce.Tick += (_, _) => Safe(OnDebounce);
        _fallback = new DispatcherTimer(DispatcherPriority.Background) { Interval = FallbackInterval };
        _fallback.Tick += (_, _) => Safe(() => ApplyToAll());
    }

    public void Start()
    {
        _settings.Saved -= OnSaved;
        _settings.Saved += OnSaved;
        // Not styling, but this is the Tweaks component that lives as long as the app and owns the live settings:
        // keep EzShell's Alignment setting in step when the alignment is changed in Windows Settings.
        TweakEngine.ExternalAlignmentAdopted -= OnExternalAlignment;
        TweakEngine.ExternalAlignmentAdopted += OnExternalAlignment;
        TaskbarAlignmentWatcher.Changed -= OnAlignmentChanged;
        TaskbarAlignmentWatcher.Changed += OnAlignmentChanged;
        Safe(Refresh);
        OnExternalAlignment(); // ApplyAll at startup may already have adopted one
    }

    /// <summary>Thread pool: TaskbarAl changed (by anyone). TweakEngine decides whether it was EzShell.</summary>
    private void OnAlignmentChanged(int value)
    {
        if (!_disposed) TweakEngine.CheckExternalAlignment(_settings);
    }

    /// <summary>Any thread: store an alignment adopted from Windows in the live settings (UI thread) and save it.</summary>
    private void OnExternalAlignment()
    {
        var d = _debounce.Dispatcher;
        d.BeginInvoke(DispatcherPriority.Background, new Action(() => Safe(() =>
        {
            if (_disposed) return;
            if (TweakEngine.TakePendingAlignment() is not { } a) return;
            _settings.Taskbar.Alignment = a;
            _settings.Save();
        })));
    }

    // Saved can be raised from any thread; hooks, timers and window handling belong to the UI thread.
    private void OnSaved(object? sender, EventArgs e)
    {
        var d = _debounce.Dispatcher;
        if (d.CheckAccess()) Safe(Refresh);
        else d.BeginInvoke(new Action(() => Safe(Refresh)));
    }

    private bool WantsStyle =>
        _settings.General.ManageTweaks && _settings.General.ManageTaskbar
        && _settings.Taskbar.Appearance != TaskbarAppearance.Default;

    private void Refresh()
    {
        if (_disposed) return;
        if (WantsStyle)
        {
            _active = true;
            _lastLogged = null; // a settings change always gets a log line, even if the result is the same
            CreateMessageWindow();
            ApplyToAll(); // also installs / removes the hooks and the fallback timer (UpdateWatching)
        }
        else
        {
            StopWatching();
            if (_active)
            {
                _active = false;
                _overdrawn = false;
                _lastLogged = null;
                var handles = TaskbarHandles();
                foreach (var h in handles) SetAccent(h, ACCENT_DISABLED, 0, 0);
                Log.Info($"Taskbar style: back to Windows default on {handles.Count} taskbar(s)");
            }
            SetStatus(null);
        }
    }

    /// <summary>Hooks and the fallback timer run only while a style is active AND can actually be seen.</summary>
    private void UpdateWatching()
    {
        if (_disposed || !_active || _overdrawn)
        {
            RemoveHooks();
            _fallback.Stop();
            return;
        }
        if (_taskbarHook == IntPtr.Zero || _taskbarMoveHook == IntPtr.Zero) InstallHooks();
        if (_foregroundHook == IntPtr.Zero) InstallForegroundHook();
        if (!_fallback.IsEnabled) _fallback.Start();
    }

    private void StopWatching()
    {
        _debounce.Stop();
        _fallback.Stop();
        _burstLeft = 0;
        RemoveHooks();
        DestroyMessageWindow();
    }

    /// <summary>
    /// A hidden top-level window (message-only windows don't get broadcasts) that receives the
    /// registered "TaskbarCreated" message Explorer broadcasts after (re)creating the taskbar,
    /// plus theme / colour / setting / display broadcasts. Only exists while a style is active.
    /// </summary>
    private void CreateMessageWindow()
    {
        if (_msgWindow != null || _disposed) return;
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        var p = new HwndSourceParameters("EzShellTaskbarWatcher")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
        };
        _msgWindow = new HwndSource(p);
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
        if (_disposed || !_active) return IntPtr.Zero;
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // Explorer restarted: old handles and hooks are dead. Re-apply a few times while the new taskbar settles;
            // the first re-application re-hooks (UpdateWatching) and re-checks whether the accent can be seen.
            Safe(RemoveTaskbarHooks);
            _lastLogged = null;
            _burstLeft = 6;
            Schedule(300);
        }
        else if (msg == NativeMethods.WM_SETTINGCHANGE || msg == WM_THEMECHANGED
                 || msg == WM_DWMCOLORIZATIONCOLORCHANGED || msg == WM_DISPLAYCHANGE)
        {
            Schedule(120);
        }
        return IntPtr.Zero;
    }

    // ---- WinEvent hooks (WINEVENT_OUTOFCONTEXT: callbacks arrive on this UI thread's message loop) ----

    private void InstallHooks()
    {
        RemoveTaskbarHooks();
        var main = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (main == IntPtr.Zero) return; // no taskbar yet: TaskbarCreated will call us again
        uint tid = NativeMethods.GetWindowThreadProcessId(main, out uint pid);
        if (tid == 0 || pid == 0) return;
        // Only events from Explorer's taskbar thread, so the callback rate stays tiny.
        _taskbarHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_OBJECT_SHOW, NativeMethods.EVENT_OBJECT_REORDER,
            IntPtr.Zero, _winEventProc, pid, tid, NativeMethods.WINEVENT_OUTOFCONTEXT);
        if (_taskbarHook == IntPtr.Zero) Log.Warn("SetWinEventHook (taskbar show/reorder) failed");
        _taskbarMoveHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero, _winEventProc, pid, tid, NativeMethods.WINEVENT_OUTOFCONTEXT);
        if (_taskbarMoveHook == IntPtr.Zero) Log.Warn("SetWinEventHook (taskbar location) failed");
    }

    private void RemoveTaskbarHooks()
    {
        if (_taskbarHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_taskbarHook); _taskbarHook = IntPtr.Zero; }
        if (_taskbarMoveHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_taskbarMoveHook); _taskbarMoveHook = IntPtr.Zero; }
    }

    private void InstallForegroundHook()
    {
        _foregroundHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
        if (_foregroundHook == IntPtr.Zero) Log.Warn("SetWinEventHook (foreground) failed");
    }

    private void RemoveHooks()
    {
        RemoveTaskbarHooks();
        if (_foregroundHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed || !_active) return;
        if (evt == NativeMethods.EVENT_SYSTEM_FOREGROUND) { Schedule(80); return; }
        if (idObject != NativeMethods.OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        if (evt != NativeMethods.EVENT_OBJECT_SHOW && evt != NativeMethods.EVENT_OBJECT_REORDER
            && evt != NativeMethods.EVENT_OBJECT_LOCATIONCHANGE) return;
        if (_handles.Contains(hwnd) || (evt == NativeMethods.EVENT_OBJECT_SHOW && IsTaskbarClass(hwnd)))
            Schedule(60);
    }

    private static bool IsTaskbarClass(IntPtr hwnd)
    {
        var sb = new System.Text.StringBuilder(32);
        return NativeMethods.GetClassName(hwnd, sb, sb.Capacity) > 0
            && (sb.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    /// <summary>Coalesces bursts of events into one re-application, at most every <see cref="MinGapMs"/> ms.</summary>
    private void Schedule(int delayMs)
    {
        if (_debounce.IsEnabled) return;
        long since = Environment.TickCount64 - _lastApplyTick;
        int wait = (int)Math.Max(delayMs, MinGapMs - since);
        _debounce.Interval = TimeSpan.FromMilliseconds(wait);
        _debounce.Start();
    }

    private void OnDebounce()
    {
        _debounce.Stop();
        ApplyToAll();
        if (_burstLeft > 0 && _active) { _burstLeft--; Schedule(500); }
    }

    private void ApplyToAll()
    {
        if (_disposed || !WantsStyle) return;
        _lastApplyTick = Environment.TickCount64;
        TaskbarHandles(_handles); // also refreshes the list used to filter hook events
        string style = $"{_settings.Taskbar.Appearance} (tint {_settings.Taskbar.TintColor})";
        if (_handles.Count == 0)
        {
            LogApply($"Taskbar style {style}: no taskbar window found; waiting for Explorer");
            UpdateWatching();
            return;
        }
        bool overdrawn = XamlDrawsBackground(_handles[0]);
        // Nothing to restyle while a game/video is fullscreen.
        if (IsFullscreenBusy())
        {
            LogApply($"Taskbar style {style}: skipped, a fullscreen app is running");
            _overdrawn = overdrawn;
            UpdateWatching();
            return;
        }
        var (state, color) = Resolve();
        var parts = new List<string>(_handles.Count);
        int ok = 0, failed = 0, hidden = 0, firstError = 0;
        for (int i = 0; i < _handles.Count; i++)
        {
            var h = _handles[i];
            string name = i == 0 ? "main" : "secondary " + i;
            if (!NativeMethods.IsWindowVisible(h)) { hidden++; parts.Add(name + " hidden"); continue; }
            int err = SetAccent(h, state, 2, color);
            if (err == 0) { ok++; parts.Add(name + " ok"); }
            else { failed++; if (firstError == 0) firstError = err; parts.Add($"{name} failed (error {err})"); }
        }
        _overdrawn = overdrawn && ok > 0;
        string where = string.Join(", ", parts);
        if (_overdrawn)
        {
            LogApply($"Taskbar style {style} applied to {_handles.Count} taskbar(s) [{where}], but this taskbar draws " +
                     $"its own XAML background over it (build {OsBuild()}), so it has no visible effect; not re-applying");
            SetStatus($"Not supported on this Windows build ({OsBuild()}): Windows 11 draws the taskbar background itself, " +
                      "on top of this style, so nothing changes. Changing that would mean injecting code into Explorer, which EzShell doesn't do.");
        }
        else if (failed > 0 && ok == 0)
        {
            LogApply($"Taskbar style {style}: Windows refused it on all {_handles.Count} taskbar(s) [{where}]");
            SetStatus($"Windows refused this style (error {firstError}). See the log for details.");
        }
        else
        {
            LogApply($"Taskbar style {style} applied to {_handles.Count} taskbar(s) [{where}]");
            SetStatus(failed > 0 ? $"Applied to {ok} of {_handles.Count} taskbars; Windows refused the rest (error {firstError})." : null);
        }
        UpdateWatching();
    }

    /// <summary>Logs an apply result once; identical re-applications (hook/timer driven) are only counted.</summary>
    private void LogApply(string line)
    {
        if (line == _lastLogged) { _silentApplies++; return; }
        if (_silentApplies > 0) line += $" (previous result repeated {_silentApplies} more time(s))";
        Log.Info(line);
        _lastLogged = line;
        _silentApplies = 0;
    }

    /// <summary>
    /// For Settings: a note when a taskbar style can't be seen on this PC, checked without applying anything.
    /// Null when it should work (or there is no taskbar to check).
    /// </summary>
    public static string? ProbeUnsupported()
    {
        try
        {
            var main = NativeMethods.FindWindow("Shell_TrayWnd", null);
            if (main == IntPtr.Zero || !XamlDrawsBackground(main)) return null;
            return $"Probably has no effect on this Windows build ({OsBuild()}): Windows 11 draws the taskbar background itself, on top of this style.";
        }
        catch { return null; }
    }

    /// <summary>
    /// True when this is the Windows 11 XAML taskbar on a build that paints its own background (22621.1344 and later):
    /// the window composition accent of Shell_TrayWnd is then hidden underneath. ExplorerPatcher-style Windows 10
    /// taskbars have no XAML island child and keep working.
    /// </summary>
    private static bool XamlDrawsBackground(IntPtr main)
    {
        if (NativeMethods.FindWindowEx(main, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) == IntPtr.Zero)
            return false;
        var (build, ubr) = OsBuildParts();
        return build > 22631 || (build >= 22621 && ubr >= 1344);
    }

    private static (int Build, int Ubr)? s_build;

    private static (int Build, int Ubr) OsBuildParts()
    {
        if (s_build is { } b) return b;
        int build = Environment.OSVersion.Version.Build, ubr = 0;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("UBR") is int u) ubr = u;
        }
        catch { }
        s_build = (build, ubr);
        return (build, ubr);
    }

    private static string OsBuild()
    {
        var (b, u) = OsBuildParts();
        return u > 0 ? $"{b}.{u}" : b.ToString();
    }

    private static bool IsFullscreenBusy()
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out int st) == 0 && st is 2 or 3 or 4) return true;
        }
        catch { }
        return false;
    }

    private (int State, uint AbgrColor) Resolve()
    {
        ParseColor(_settings.Taskbar.TintColor, out byte a, out byte r, out byte g, out byte b);
        int state;
        switch (_settings.Taskbar.Appearance)
        {
            case TaskbarAppearance.Transparent: state = ACCENT_ENABLE_TRANSPARENTGRADIENT; break;
            case TaskbarAppearance.Blur: state = ACCENT_ENABLE_BLURBEHIND; break;
            case TaskbarAppearance.Acrylic: state = ACCENT_ENABLE_ACRYLICBLURBEHIND; if (a == 0) a = 1; break;
            case TaskbarAppearance.Opaque: state = ACCENT_ENABLE_GRADIENT; a = 0xFF; break;
            default: state = ACCENT_DISABLED; break;
        }
        uint abgr = ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
        return (state, abgr);
    }

    internal static void ParseColor(string? text, out byte a, out byte r, out byte g, out byte b)
    {
        a = 0x99; r = g = b = 0x20;
        try
        {
            var t = (text ?? "").Trim().TrimStart('#');
            if (t.Length == 6) t = "FF" + t;
            if (t.Length != 8) return;
            uint v = Convert.ToUInt32(t, 16);
            a = (byte)(v >> 24); r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
        }
        catch { }
    }

    private static List<IntPtr> TaskbarHandles() => TaskbarHandles(new List<IntPtr>(2));

    private static List<IntPtr> TaskbarHandles(List<IntPtr> list)
    {
        list.Clear();
        var main = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) list.Add(main);
        IntPtr h = IntPtr.Zero;
        while (true)
        {
            h = NativeMethods.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null);
            if (h == IntPtr.Zero) break;
            list.Add(h);
        }
        return list;
    }

    /// <summary>Returns 0 on success, else the Win32 error (or -1 when Windows gave none).</summary>
    private int SetAccent(IntPtr hwnd, int state, int flags, uint color)
    {
        int size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        if (_accentBuffer == IntPtr.Zero) _accentBuffer = Marshal.AllocHGlobal(size); // one buffer for the app's lifetime
        var accent = new NativeMethods.AccentPolicy { AccentState = state, AccentFlags = flags, GradientColor = color, AnimationId = 0 };
        Marshal.StructureToPtr(accent, _accentBuffer, false);
        var data = new NativeMethods.WindowCompositionAttributeData
        {
            Attribute = WCA_ACCENT_POLICY, Data = _accentBuffer, SizeOfData = size,
        };
        if (NativeMethods.SetWindowCompositionAttribute(hwnd, ref data) != 0) return 0;
        int err = Marshal.GetLastWin32Error();
        return err != 0 ? err : -1;
    }

    private static void Safe(Action a)
    {
        try { a(); } catch (Exception ex) { Log.Error("TaskbarStyler error", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Saved -= OnSaved;
        TweakEngine.ExternalAlignmentAdopted -= OnExternalAlignment;
        TaskbarAlignmentWatcher.Changed -= OnAlignmentChanged;
        StopWatching();
        if (_active)
        {
            Safe(() => { foreach (var h in TaskbarHandles()) SetAccent(h, ACCENT_DISABLED, 0, 0); });
            _active = false;
        }
        StatusText = null;
        if (_accentBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_accentBuffer); _accentBuffer = IntPtr.Zero; }
    }
}
