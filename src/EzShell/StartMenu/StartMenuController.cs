using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Owns the classic Start menu: the window, the app index, icon loading, and the input hooks that
/// intercept the Win key and the taskbar Start button (and the taskbar mouse wheel, for volume).
/// Create and use on the UI thread.
/// </summary>
public sealed class StartMenuController : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private RecentPrograms? _recents;
    private IconLoader? _icons;
    private AppIndex? _index;
    private StartButtonLocator? _locator;
    private InputHooks? _hooks;
    private StartMenuWindow? _window;
    private bool _started;
    private bool _disposed;
    private long _lastToggleTick;
    /// <summary>Set from the menu's visibility callback (and just before opening); readable from any thread.</summary>
    private volatile bool _menuOpen;

    /// <summary>True while the classic menu is open or opening. Any thread (never reads WPF state).</summary>
    public bool MenuOpen => _menuOpen;

    /// <summary>
    /// Raised on the UI thread when the menu closed or released its caches: a good moment to schedule a
    /// memory trim (one skipped while the menu was open is rescheduled this way).
    /// </summary>
    public event Action? MemoryActivity;

    public StartMenuController(AppSettings settings)
    {
        _settings = settings;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    /// <summary>Starts indexing and installs the hooks according to the settings.</summary>
    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;

        _recents = new RecentPrograms();
        _recents.Load();
        _icons = new IconLoader(_dispatcher);
        _index = new AppIndex();
        _index.Updated += () => _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(OnIndexUpdated));
        _index.Start();
        _locator = new StartButtonLocator();
        _hooks = new InputHooks(OnHookRequest, _locator);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            string before = UserInfo.DisplayNameOrUser;
            UserInfo.ResolveDisplayName();
            if (UserInfo.DisplayNameOrUser != before)
                _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    try { if (_window != null && !_window.IsMenuVisible) _window.ApplySettings(); }
                    catch (Exception ex) { Log.Error("Refreshing user name failed", ex); }
                }));
        });

        _settings.Saved += OnSettingsSaved;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        ApplySettings();

        // Create the empty window (and its native handle) while idle so the first open is quick; its
        // contents are built on the first open, so an unused menu costs almost nothing.
        _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try { if (!_disposed && _settings.StartMenu.Enabled) EnsureWindow().PrepareHandle(); }
            catch (Exception ex) { Log.Error("Pre-creating the Start menu failed", ex); }
        }));
    }

    /// <summary>Opens or closes the classic menu (used by the tray menu).</summary>
    public void Toggle()
    {
        if (_disposed) return;
        // Delay a little so a closing tray menu does not immediately take focus back.
        var timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_disposed) ToggleCore(null, fromHook: false);
        };
        timer.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _settings.Saved -= OnSettingsSaved; } catch { }
        try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }

        // Hooks first: nothing may stay installed.
        try { _hooks?.Dispose(); } catch (Exception ex) { Log.Error("Removing hooks failed", ex); }
        try { _locator?.Dispose(); } catch { }
        try { _index?.Dispose(); } catch { }
        try { _icons?.Dispose(); } catch { }
        var w = _window;
        _window = null;
        try
        {
            if (w != null)
            {
                if (_dispatcher.CheckAccess()) w.CloseForGood();
                else _dispatcher.BeginInvoke(new Action(() => { try { w.CloseForGood(); } catch { } }));
            }
        }
        catch { }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        try { _hooks?.Uninstall(); } catch { }
    }

    private void OnSettingsSaved(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            ApplySettings();
            try { _window?.ApplySettings(); }
            catch (Exception ex) { Log.Error("Applying settings to the Start menu failed", ex); }
        }));
    }

    private void ApplySettings()
    {
        if (_hooks == null || _locator == null) return;
        var s = _settings.StartMenu;
        bool winKey = s.Enabled && s.WinKeyOpens == OpenTarget.ClassicMenu;
        bool button = s.Enabled && s.StartButtonOpens == OpenTarget.ClassicMenu;
        _hooks.Configure(winKey, button, s.ShiftOpensWindowsStart);
        // Taskbar volume is independent of the Start menu switch; it only shares the mouse hook.
        var t = _settings.Taskbar;
        var wheel = Enum.IsDefined(t.WheelVolume) ? t.WheelVolume : WheelVolumeMode.Off;
        _hooks.ConfigureVolume(wheel, t.MiddleClickMute);
        _hooks.ConfigureAutomation(_settings.General.AcceptAutomatedInput);

        try
        {
            // The locator (event driven; UI Automation only after taskbar changes) finds the Start button.
            if (winKey || button) _locator.Start(); // also used to place the menu above a centered Start button
            else _locator.Stop();

            if (winKey || button || wheel != WheelVolumeMode.Off) _hooks.Install();
            else _hooks.Uninstall();
        }
        catch (Exception ex)
        {
            Log.Error("Updating input hooks failed", ex);
        }

        if (!s.Enabled && _window?.IsMenuVisible == true) _window.HideMenu();
    }

    /// <summary>Called on the hook thread: must only post.</summary>
    private void OnHookRequest(HookRequest request, Native.POINT pt)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => HandleHookRequest(request, pt)));
    }

    private void HandleHookRequest(HookRequest request, Native.POINT pt)
    {
        try
        {
            if (_disposed) return;
            switch (request)
            {
                case HookRequest.ToggleFromKeyboard:
                    ToggleCore(null, fromHook: true, everyTime: true);
                    break;
                case HookRequest.ToggleFromMouse:
                    ToggleCore(pt, fromHook: true);
                    break;
                case HookRequest.OutsideClick:
                    _window?.OnOutsideClick(pt);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Handling {request} failed", ex);
        }
        finally
        {
            if (request != HookRequest.OutsideClick) _hooks?.AckRequest();
        }
    }

    /// <param name="everyTime">
    /// Keyboard: each request is one press of the Win key, so none may be dropped, also not one right after the menu
    /// closed. A double click on Start counts once.
    /// </param>
    private void ToggleCore(Native.POINT? clickPoint, bool fromHook, bool everyTime = false)
    {
        long now = Environment.TickCount64;
        if (!everyTime && now - _lastToggleTick < 150) return;
        _lastToggleTick = now;

        try
        {
            var w = EnsureWindow();
            if (w.IsMenuVisible)
            {
                w.HideMenu();
                return;
            }
            _menuOpen = true; // before the build: no trim may start while the menu is being built/shown
            _index?.RefreshIfStale();
            w.ShowMenu(clickPoint);
        }
        catch (Exception ex)
        {
            Log.Error("Opening the classic Start menu failed", ex);
            try { _window?.HideMenu(); } catch { }
            try { _menuOpen = _window?.IsMenuVisible == true; } catch { _menuOpen = false; }
            if (!_menuOpen) RaiseMemoryActivity();
            if (fromHook)
            {
                // Do not leave the user without any Start menu.
                InputHooks.SendWindowsStartPress();
            }
            // The app restarts itself after this one (see App.OnDispatcherUnhandledException): pass it on.
            if (App.IsRenderThreadFailure(ex))
                _dispatcher.BeginInvoke(new Action(() => ExceptionDispatchInfo.Throw(ex)));
        }
    }

    private StartMenuWindow EnsureWindow()
    {
        if (_window != null) return _window;
        // A queued idle/tray callback must not build a window on top of disposed index/icons/locator.
        if (_disposed) throw new ObjectDisposedException(nameof(StartMenuController));
        if (!_started) throw new InvalidOperationException("The Start menu controller was not started");
        _window = new StartMenuWindow(_settings, _index!, _icons!, _recents!, _locator!, visible =>
        {
            _menuOpen = visible;
            if (_hooks != null) _hooks.MenuVisible = visible;
            if (!visible) RaiseMemoryActivity();
        }, RaiseMemoryActivity);
        return _window;
    }

    private void RaiseMemoryActivity()
    {
        try { MemoryActivity?.Invoke(); }
        catch (Exception ex) { Log.Warn("Memory activity handler failed: " + ex.Message); }
    }

    private void OnIndexUpdated()
    {
        try { _window?.OnIndexUpdated(); }
        catch (Exception ex) { Log.Error("Refreshing the Start menu after indexing failed", ex); }
    }
}
