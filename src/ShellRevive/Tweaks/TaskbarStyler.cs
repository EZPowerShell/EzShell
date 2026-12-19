using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using ShellRevive.Core;

namespace ShellRevive.Tweaks;

/// <summary>
/// EXPERIMENTAL. Applies a composition accent (transparent/blur/acrylic/opaque) to the taskbar windows.
/// Explorer resets the accent regularly, so it is re-applied on a short timer while active.
/// </summary>
public sealed class TaskbarStyler : IDisposable
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_GRADIENT = 1;
    private const int ACCENT_ENABLE_TRANSPARENTGRADIENT = 2;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private bool _active;
    private bool _disposed;
    private HwndSource? _msgWindow;
    private uint _taskbarCreated;
    private int _fastTicks;
    private static readonly TimeSpan SlowInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(150);

    public TaskbarStyler(AppSettings settings)
    {
        _settings = settings;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SlowInterval };
        _timer.Tick += (_, _) => Safe(OnTick);
    }

    public void Start()
    {
        _settings.Saved -= OnSaved;
        _settings.Saved += OnSaved;
        Safe(CreateMessageWindow);
        Safe(Refresh);
    }

    /// <summary>
    /// A hidden top-level window (message-only windows don't get broadcasts) that receives the
    /// registered "TaskbarCreated" message Explorer broadcasts after (re)creating the taskbar.
    /// </summary>
    private void CreateMessageWindow()
    {
        if (_msgWindow != null || _disposed) return;
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        var p = new HwndSourceParameters("ShellReviveTaskbarWatcher")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
        };
        _msgWindow = new HwndSource(p);
        _msgWindow.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_disposed && _taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // Explorer restarted: old handles are dead. Re-apply quickly for a few seconds while the new taskbar settles.
            _fastTicks = 20;
            _timer.Interval = FastInterval;
            if (WantsStyle) { _active = true; if (!_timer.IsEnabled) _timer.Start(); }
        }
        return IntPtr.Zero;
    }

    private void OnTick()
    {
        if (_fastTicks > 0 && --_fastTicks == 0) _timer.Interval = SlowInterval;
        ApplyToAll();
    }

    // Saved can be raised from any thread; the DispatcherTimer and window handling belong to the UI thread.
    private void OnSaved(object? sender, EventArgs e)
    {
        var d = _timer.Dispatcher;
        if (d.CheckAccess()) Safe(Refresh);
        else d.BeginInvoke(new Action(() => Safe(Refresh)));
    }

    private bool WantsStyle => _settings.General.ManageTweaks && _settings.Taskbar.Appearance != TaskbarAppearance.Default;

    private void Refresh()
    {
        if (_disposed) return;
        if (WantsStyle)
        {
            _active = true;
            ApplyToAll();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            if (_active)
            {
                _active = false;
                foreach (var h in TaskbarHandles()) SetAccent(h, ACCENT_DISABLED, 0, 0);
            }
        }
    }

    private void ApplyToAll()
    {
        if (_disposed || !WantsStyle) return;
        // Nothing to restyle while a game/video is fullscreen or the taskbar isn't visible.
        if (IsFullscreenBusy()) return;
        var (state, color) = Resolve();
        foreach (var h in TaskbarHandles())
            if (NativeMethods.IsWindowVisible(h)) SetAccent(h, state, 2, color);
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

    private static List<IntPtr> TaskbarHandles()
    {
        var list = new List<IntPtr>();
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

    private static void SetAccent(IntPtr hwnd, int state, int flags, uint color)
    {
        var accent = new NativeMethods.AccentPolicy { AccentState = state, AccentFlags = flags, GradientColor = color, AnimationId = 0 };
        int size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size,
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static void Safe(Action a)
    {
        try { a(); } catch (Exception ex) { Log.Error("TaskbarStyler error", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _settings.Saved -= OnSaved;
        if (_msgWindow != null) { Safe(() => { _msgWindow.RemoveHook(WndProc); _msgWindow.Dispose(); }); _msgWindow = null; }
        if (_active)
        {
            Safe(() => { foreach (var h in TaskbarHandles()) SetAccent(h, ACCENT_DISABLED, 0, 0); });
            _active = false;
        }
    }
}
