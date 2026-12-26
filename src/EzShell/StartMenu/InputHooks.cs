using System.Runtime.InteropServices;
using EzShell.Core;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>What the hooks ask the UI thread to do.</summary>
internal enum HookRequest
{
    ToggleFromKeyboard,
    ToggleFromMouse,
    OutsideClick,
}

/// <summary>
/// Low-level keyboard and mouse hooks on a dedicated thread with its own message loop.
/// Intercepts a lone Win key press (and Ctrl+Esc) and left clicks on the taskbar Start button, and turns
/// the mouse wheel / middle click over the taskbar into volume up/down/mute (WheelVolume setting).
/// All state below the "hook thread only" marker is touched exclusively by the hook thread.
/// </summary>
internal sealed class InputHooks : IDisposable
{
    /// <summary>
    /// dwExtraInfo stamped on every event we inject so our own hook lets it through. Even on purpose: PowerToys takes
    /// odd values for its own keys, and would not remap a key we held back and send on.
    /// </summary>
    public static readonly IntPtr Marker = new(0x53525632);

    private const long GuestCacheMs = 2000;
    private const long StaleWinMs = 1500;     // no Win event for this long while "pending" => assume we lost the key-up
    private const long StaleWinNoRepeatMs = 8000; // same, when keys don't auto-repeat (Filter Keys, Sticky Keys)
    private const long RepeatSlackMs = 400;   // an auto-repeat may come this much later than the keyboard settings say
    private const long LockRepeatMs = 1500;   // after Win+L: L key downs closer together than this are its auto-repeat
    private const uint TypeAheadMs = 1500;    // keys typed while the menu opens are held back this long at most
    private const long UiHungMs = 2000;       // UI did not handle a request in this time => let Windows handle Win
    private const long StaleMouseUpMs = 5000;
    private const uint WatchdogMs = 5000;     // how often the hook thread checks that its hooks are still alive
    private const int HookDeadMs = 2000;      // input newer than this that neither hook saw => hooks were removed
    private const long BarCacheMs = 2000;     // how long the cached taskbar window handles are trusted
    private const long WheelResetMs = 600;    // a partial wheel delta older than this is forgotten
    private const int MaxVolumeSteps = 25;    // per posted request (a flung free-spinning wheel)
    private const uint VerifyTimeoutMs = 600; // a held click near Start goes back to Windows if UIA takes longer
    private const uint SlowHookMs = 200;      // a Win key handled later than this may also have reached Windows

    // Private thread messages for the hook thread's own loop (posted by the hooks, handled outside them).
    private const uint WM_APP_VOLUME = WM_APP + 1; // wParam = signed number of steps
    private const uint WM_APP_MUTE = WM_APP + 2;
    private const uint WM_APP_REHOOK = WM_APP + 3; // the set of wanted hooks changed
    private const uint WM_APP_VERIFIED = WM_APP + 4; // wParam = held click number, lParam = 1: it is the Start button
    private const uint WM_APP_SLOW = WM_APP + 5;     // wParam = how late (ms) the hook saw a Win key down
    private const uint WM_APP_MENUREADY = WM_APP + 6; // the UI handled a request to open or close the menu

    private readonly Action<HookRequest, POINT> _post;
    private readonly StartButtonLocator _locator;
    private readonly object _gate = new();

    // Configuration (written by UI thread, read by hook thread).
    private volatile bool _winKeyClassic;
    private volatile bool _startButtonClassic;
    private volatile bool _shiftOpensWindows;
    private volatile int _wheelMode;          // (int)WheelVolumeMode
    private volatile bool _middleClickMute;
    private volatile bool _acceptInjected;    // treat other software's injected input like real input

    private volatile bool _menuVisible;

    /// <summary>
    /// Set by the UI thread while the classic menu is shown. While it is, the mouse hook is installed even
    /// when nothing else needs it (it reports clicks outside the menu).
    /// </summary>
    public bool MenuVisible
    {
        get => _menuVisible;
        set
        {
            if (_menuVisible == value) return;
            _menuVisible = value;
            RequestRehook();
        }
    }

    /// <summary>
    /// Only the hooks a feature needs are installed: every low-level hook wakes this thread for each key
    /// press or mouse move system-wide. Keyboard: the Win key / Ctrl+Esc. Mouse: the Start button, taskbar
    /// volume, the open menu (outside clicks), or a held Win key (Win + click must not open the menu, and
    /// without a mouse hook the click can't be seen). Evaluated on the hook thread only.
    /// </summary>
    private bool WantKeyboard => _winKeyClassic;
    private bool WantMouse => _startButtonClassic || _wheelMode != (int)WheelVolumeMode.Off || _menuVisible || _winPending;

    private Thread? _thread;
    private uint _threadId;
    private long _requestPostedTick; // 0 = no unacknowledged request

    // ---- hook thread only ----
    private LowLevelProc? _kbProc;
    private LowLevelProc? _mouseProc;
    private IntPtr _kbHook;
    private IntPtr _mouseHook;
    private bool _winPending;
    private uint _pendingVk;
    private bool _comboInjected;   // we injected a Win down; the real Win up must pass through
    private bool _comboConsumed;   // something else happened; swallow Win up without toggling
    private uint _swallowWinUpVk;  // after Win+L: swallow a late Win up for this key
    private long _swallowWinUpUntil;
    private uint _shiftWinVk;      // Win key pressed with Shift and passed to Windows, while nothing else was pressed
    private long _lockRepeatTick;  // after Win+L: last L key down (0 = L was released)
    private long _winSilenceMs = StaleWinMs; // how long a held Win may stay silent before its key-up counts as lost
    private readonly List<KBDLLHOOKSTRUCT> _typedAhead = new(); // keys held back until the menu has the focus
    private UIntPtr _typeAheadTimer;
    private bool _sendingAhead;    // the held keys are being sent on right now
    private bool _opening;         // the last toggle request opens the menu (false: it closes it)
    private int _togglesPending;   // open/close requests the UI has not handled yet (Interlocked)
    private bool _winRepeats;      // this keyboard auto-repeats a held Win key (seen at least once)
    private uint _guestPid;        // cache for ForegroundWantsWinKey
    private bool _guestResult;
    private long _guestTick;
    private uint _elevatedPid;     // cache for ForegroundIsElevated
    private bool _elevatedResult;
    private long _elevatedTick;
    private long _lastWinEventTick;
    private bool _swallowEscUp;
    private long _escTick;
    private bool _swallowLUp;
    private long _swallowLUpSince;
    private int _errorCount;
    private uint _kbSeen;          // GetTickCount of the last keyboard / mouse hook callback (watchdog)
    private uint _mouseSeen;
    private long _winSeenTick = long.MinValue / 2; // last Win key event the keyboard hook was called for, whoever sent it
    private long _blindTick = long.MinValue / 2;   // last watchdog sample at which the hooks could not see input (elevated window, UAC prompt)
    private uint _lastInputSample; // GetLastInputInfo time at the previous watchdog sample
    private int _reinstallCount;
    private IntPtr[] _bars = Array.Empty<IntPtr>(); // Shell_TrayWnd first (if any), then Shell_SecondaryTrayWnd
    private IntPtr _trayNotify;    // TrayNotifyWnd child of Shell_TrayWnd (may be absent on Windows 11)
    private long _barsTick = long.MinValue / 2;
    private int _wheelAccum;       // partial wheel delta (high-resolution wheels send less than WHEEL_DELTA)
    private long _wheelTick;
    private bool _swallowMUp;      // we swallowed a middle down on the tray: swallow its up and mute
    private long _swallowMUpSince;
    private int _injectErrors;
    // A left click near a Start button whose position may be stale, held until UI Automation says what it hit.
    private bool _held;
    private bool _heldUp;          // its button-up came (and was swallowed) while it was held
    private POINT _heldPt;
    private int _heldSeq;
    private UIntPtr _heldTimer;
    private int _slowLogs;
    private int _leakLogs;

    public InputHooks(Action<HookRequest, POINT> post, StartButtonLocator locator)
    {
        _post = post;
        _locator = locator;
    }

    public bool IsInstalled => _thread != null;

    /// <summary>Updates what the hooks intercept. Safe to call from any thread.</summary>
    public void Configure(bool winKeyClassic, bool startButtonClassic, bool shiftOpensWindows)
    {
        _winKeyClassic = winKeyClassic;
        _startButtonClassic = startButtonClassic;
        _shiftOpensWindows = shiftOpensWindows;
        RequestRehook();
    }

    /// <summary>Updates the taskbar wheel volume / middle-click mute behavior. Safe to call from any thread.</summary>
    public void ConfigureVolume(WheelVolumeMode wheel, bool middleClickMute)
    {
        _wheelMode = Enum.IsDefined(wheel) ? (int)wheel : (int)WheelVolumeMode.Off;
        _middleClickMute = middleClickMute && wheel != WheelVolumeMode.Off;
        RequestRehook();
    }

    /// <summary>Whether input injected by other software (automation tools) is handled like real input. Any thread.</summary>
    public void ConfigureAutomation(bool acceptInjected) => _acceptInjected = acceptInjected;

    /// <summary>Asks the hook thread to add or remove hooks to match the configuration (any thread).</summary>
    private void RequestRehook()
    {
        try
        {
            uint tid = _threadId;
            if (_thread != null && tid != 0) PostThreadMessage(tid, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>The UI thread calls this after it handled a request: it is alive, and the menu is open or closed by now.</summary>
    public void AckRequest()
    {
        Interlocked.Exchange(ref _requestPostedTick, 0);
        if (Interlocked.Decrement(ref _togglesPending) < 0) Interlocked.Increment(ref _togglesPending); // given up on meanwhile
        uint tid = _threadId;
        if (tid != 0) PostThreadMessage(tid, WM_APP_MENUREADY, IntPtr.Zero, IntPtr.Zero);
    }

    public void Install()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            // Not disposed on purpose: the thread may still signal it after a timeout.
            var ready = new ManualResetEventSlim(false);
            bool ok = false;
            var t = new Thread(() => HookThread(ready, r => ok = r))
            {
                IsBackground = true,
                Name = "EzShell input hooks",
                Priority = ThreadPriority.Highest,
            };
            t.Start();
            bool signaled = ready.Wait(5000);
            if (!signaled)
                Log.Warn("Hook thread did not report ready in time; keeping it so it can be stopped later");
            else if (!ok)
            {
                // Thread exits on its own when installation failed.
                t.Join(1000);
                Log.Warn("Input hooks are not installed; the Win key, Start button and taskbar wheel keep their Windows behavior");
                return;
            }
            _thread = t;
            Log.Info("Input hooks installed");
        }
    }

    public void Uninstall()
    {
        lock (_gate)
        {
            var t = _thread;
            if (t == null) return;
            try
            {
                if (!PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero))
                    Log.Warn($"PostThreadMessage(WM_QUIT) failed: {Marshal.GetLastWin32Error()}");
                if (t.Join(3000))
                    _thread = null;
                else
                {
                    // Keep _thread set so a later Install() can't start a second thread that overwrites
                    // the hook delegates while the old hooks may still be live.
                    Log.Warn("Hook thread did not exit in time");
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Uninstalling hooks failed", ex);
            }
            Log.Info("Input hooks removed");
        }
    }

    public void Dispose() => Uninstall();

    private void HookThread(ManualResetEventSlim ready, Action<bool> setResult)
    {
        UIntPtr timer = UIntPtr.Zero;
        try
        {
            _threadId = GetCurrentThreadId();
            // Force creation of this thread's message queue so PostThreadMessage works.
            PeekMessage(out _, IntPtr.Zero, WM_USER, WM_USER, PM_NOREMOVE);

            _kbProc = KeyboardProc;
            _mouseProc = MouseProc;
            SetHooks();

            bool ok = _kbHook != IntPtr.Zero || _mouseHook != IntPtr.Zero;
            setResult(ok);
            ready.Set();
            if (!ok) return;

            // Windows silently removes a low-level hook whose callback once exceeded LowLevelHooksTimeout
            // (e.g. this process was paged out or the machine was busy). Nothing tells us, so a thread
            // timer compares the system's last-input time with the last time our hooks were called.
            timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, WatchdogMs, IntPtr.Zero);

            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_TIMER)
                {
                    if (_heldTimer != UIntPtr.Zero && (UIntPtr)(ulong)(long)msg.wParam == _heldTimer)
                    {
                        bool start = _held && _locator.IsInLastKnownStart(_heldPt);
                        if (_held)
                            LogLater("Checking a click next to the Start button took too long; "
                                     + (start ? "it is where the button was last seen, so opening the menu" : "passing it to Windows"));
                        ResolveHeldClick(start);
                        continue;
                    }
                    if (_typeAheadTimer != UIntPtr.Zero && (UIntPtr)(ulong)(long)msg.wParam == _typeAheadTimer)
                    {
                        // The UI is busy or stuck. Stop holding keys, so the keyboard works again.
                        Interlocked.Exchange(ref _togglesPending, 0);
                        ReleaseTypedAhead();
                        continue;
                    }
                    CheckHooksAlive();
                    WarmHookPaths();
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_MENUREADY)
                {
                    // Not in the middle of Ctrl+V or Shift+A: the modifier's key-up asks again.
                    if (Volatile.Read(ref _togglesPending) == 0 && !StillDown(_typedAhead).Exists(IsModifier)) ReleaseTypedAhead();
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_VERIFIED)
                {
                    if (_held && (int)(long)msg.wParam == _heldSeq) ResolveHeldClick(start: msg.lParam != IntPtr.Zero);
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_SLOW)
                {
                    if (msg.wParam == IntPtr.Zero)
                        LogLater("Windows also got a Win key down the hook had swallowed (hook answered too late); released it without opening Windows Start");
                    else if (_slowLogs++ < 10)
                        LogLater($"The keyboard hook saw a Win key {(long)msg.wParam} ms late (process paged out or busy); Windows may have handled it too");
                    continue;
                }
                // Volume keys are injected here, outside the hook callbacks (posted by MouseProc).
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_VOLUME)
                {
                    InjectVolumeSteps((int)(long)msg.wParam);
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_MUTE)
                {
                    InjectVolumeKey(VK_VOLUME_MUTE, 1);
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_REHOOK)
                {
                    UpdateHooks();
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            LogLater("Hook thread crashed", ex);
            try { ready.Set(); } catch { }
        }
        finally
        {
            if (timer != UIntPtr.Zero) KillTimer(IntPtr.Zero, timer);
            DropHeldClick();
            ReleaseInjectedWin();
            ReleaseTypedAhead();
            RemoveHooks();
        }
    }

    /// <summary>
    /// Everything on the hook thread logs through this. Every key press and mouse move in Windows waits for that
    /// thread, and writing a file can take long (busy disk, antivirus, AppData on a server).
    /// </summary>
    private static void LogLater(string message, Exception? ex = null) =>
        ThreadPool.UnsafeQueueUserWorkItem(_ => { if (ex == null) Log.Warn(message); else Log.Error(message, ex); }, null);

    private void SetHooks()
    {
        bool kb = WantKeyboard, mouse = WantMouse;
        if (!kb && !mouse) kb = mouse = true; // not expected (the controller uninstalls instead); be safe
        _kbSeen = _mouseSeen = (uint)Environment.TickCount;
        if (kb) InstallKeyboardHook();
        if (mouse) InstallMouseHook();
    }

    private void InstallKeyboardHook()
    {
        _kbSeen = (uint)Environment.TickCount;
        // A Win press from before this hook existed (EzShell started from the Windows Start menu, the Win key option
        // just switched on) is not one it missed: forget it, or the watchdog would re-install the hook for it.
        _ = WentDownSinceLastAsked(VK_LWIN) | WentDownSinceLastAsked(VK_RWIN);
        _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc!, GetModuleHandle(null), 0);
        if (_kbHook == IntPtr.Zero) LogLater($"SetWindowsHookEx(WH_KEYBOARD_LL) failed: {Marshal.GetLastWin32Error()}");
    }

    private void InstallMouseHook()
    {
        _mouseSeen = (uint)Environment.TickCount;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, GetModuleHandle(null), 0);
        if (_mouseHook == IntPtr.Zero) LogLater($"SetWindowsHookEx(WH_MOUSE_LL) failed: {Marshal.GetLastWin32Error()}");
    }

    /// <summary>Hook thread (message loop, never inside a hook callback): adds/removes hooks as configured.</summary>
    private void UpdateHooks()
    {
        try
        {
            bool kb = WantKeyboard, mouse = WantMouse;
            if (!kb && !mouse) return; // everything off: the controller uninstalls the whole thread
            if (kb && _kbHook == IntPtr.Zero) InstallKeyboardHook();
            else if (!kb && _kbHook != IntPtr.Zero)
            {
                ResetKeyState(); // never leave an injected Win down behind
                UnhookWindowsHookEx(_kbHook);
                _kbHook = IntPtr.Zero;
                mouse = WantMouse; // a pending Win (which wanted the mouse hook) was just dropped
            }
            if (mouse && _mouseHook == IntPtr.Zero) InstallMouseHook();
            else if (!mouse && _mouseHook != IntPtr.Zero)
            {
                DropHeldClick();
                _swallowLUp = false;
                _swallowMUp = false;
                _wheelAccum = 0;
                UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            _missStreak = 0;
        }
        catch (Exception ex)
        {
            if (_errorCount++ < 20) LogLater("Updating input hooks failed", ex);
        }
    }

    private void RemoveHooks()
    {
        if (_kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
    }

    /// <summary>
    /// Hook thread, on the watchdog timer: if the user produced input that neither hook saw, the hooks
    /// were removed by the system. Re-install them (and drop any half-finished Win key state, whose
    /// key-up we may have missed, so the injected Win down cannot stay stuck).
    /// </summary>
    private int _missStreak;
    private POINT _watchCursor;

    private void CheckHooksAlive()
    {
        try
        {
            bool kb = _kbHook != IntPtr.Zero, mouse = _mouseHook != IntPtr.Zero;
            if (!kb && !mouse) return;
            long now = Environment.TickCount64;
            DropLostWin(now);
            if (kb && KeyboardHookMissedWin(now))
            {
                if (_reinstallCount++ < 20) LogLater("The keyboard hook missed a Win key press (removed by Windows?); re-installing it");
                ResetKeyState();
                UnhookWindowsHookEx(_kbHook);
                InstallKeyboardHook();
                return;
            }
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref lii)) return;
            // The cursor position tells mouse input from keyboard input when only one hook is installed.
            bool cursorMoved = GetCursorPos(out var cur) && (cur.X != _watchCursor.X || cur.Y != _watchCursor.Y);
            _watchCursor = cur;
            bool newInput = lii.dwTime != _lastInputSample;
            _lastInputSample = lii.dwTime;
            if ((kb && (int)(lii.dwTime - _kbSeen) <= HookDeadMs) || (mouse && (int)(lii.dwTime - _mouseSeen) <= HookDeadMs)) { _missStreak = 0; return; }
            // No input since the previous sample: the same old input (e.g. a mouse move a keyboard-only hook
            // never sees) must not count as a miss again every few seconds.
            if (!newInput) return;
            // Recent input that the missing hook would have seen (moving mouse without a mouse hook, or a
            // keyboard-only hook with the pointer moving) says nothing about the hook we have.
            if (!mouse && cursorMoved) { _missStreak = 0; return; }
            if (!kb && !cursorMoved) { _missStreak = 0; return; } // probably typing
            // Low-level hooks never see input aimed at an elevated window or the secure desktop (UAC prompt,
            // lock screen: no foreground window), while GetLastInputInfo still advances. That isn't a dead hook.
            if (GetForegroundWindow() == IntPtr.Zero || ForegroundIsElevated(now)) { _missStreak = 0; return; }
            // Require consecutive misses so one unlucky sample doesn't reset state; a keyboard-only hook can't
            // tell typing from clicks/wheel without movement, so it waits one sample longer.
            if (++_missStreak < (kb && mouse ? 2 : 3)) return;
            _missStreak = 0;
            // Win is held (auto-repeat keeps _lastWinEventTick fresh): don't pull the rug out mid-press.
            if (_winPending) return;

            if (_reinstallCount++ < 20) LogLater("Input hooks stopped receiving input (removed by Windows?); re-installing them");
            ResetKeyState();
            DropHeldClick();
            _swallowLUp = false;
            _swallowMUp = false;
            _wheelAccum = 0;
            RemoveHooks();
            SetHooks();
        }
        catch (Exception ex)
        {
            if (_errorCount++ < 20) LogLater("Hook watchdog failed", ex);
        }
    }

    /// <summary>
    /// The check below calls the hooks alive as long as either one is called, so with a moving mouse it can't see
    /// that Windows removed only the keyboard hook: Win would open the Windows Start menu until the user happened to
    /// type for ten seconds. Windows remembers whether a key went down since it was last asked; a Win press it knows
    /// of and our hook was never called for means the hook is gone. (Another program may have asked in between; then
    /// the slower check still finds it.) Presses while an elevated window or a UAC prompt has the focus don't count,
    /// also when it has just lost the focus: Win pressed there opens Windows' Start menu, which has it by the time
    /// this looks.
    /// </summary>
    private bool KeyboardHookMissedWin(long now)
    {
        bool pressed = WentDownSinceLastAsked(VK_LWIN) | WentDownSinceLastAsked(VK_RWIN); // always ask both: it resets them
        if (GetForegroundWindow() == IntPtr.Zero || ForegroundIsElevated(now)) _blindTick = now;
        return MissedWin(pressed, now - _winSeenTick, now - _blindTick);
    }

    /// <summary>
    /// Windows knows of a Win press, the keyboard hook was not called for one for two watchdog rounds, and in that
    /// time no window had the focus that hides the keyboard from the hook.
    /// </summary>
    internal static bool MissedWin(bool pressed, long sinceSeenMs, long sinceBlindMs) =>
        pressed && sinceSeenMs > 2 * WatchdogMs && sinceBlindMs > 2 * WatchdogMs;

    // ------------------------------------------------------------------------------------------
    // Keyboard

    private unsafe IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        _kbSeen = (uint)Environment.TickCount;
        if (nCode >= 0)
        {
            bool wasPending = _winPending;
            bool swallow = false;
            try
            {
                var k = *(KBDLLHOOKSTRUCT*)lParam;
                if (k.vkCode is VK_LWIN or VK_RWIN) _winSeenTick = Environment.TickCount64;
                swallow = HandleKey((int)wParam, k);
            }
            catch (Exception ex)
            {
                ResetKeyState();
                if (_errorCount++ < 20) LogLater("Keyboard hook error", ex);
            }
            if (wasPending != _winPending) SyncMouseHookForWin();
            if (swallow) return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>
    /// Keyboard hook callback, when a Win press started or ended: the mouse hook is also wanted while Win is
    /// held (to see Win + click). Hooks are never installed inside a hook callback, so this only posts the
    /// re-hook message to this thread's queue; the message loop adds/removes the mouse hook right after.
    /// Posted only on Win down/up transitions, and only when the mouse hook state has to change.
    /// </summary>
    private void SyncMouseHookForWin()
    {
        try
        {
            if (WantMouse == (_mouseHook != IntPtr.Zero)) return;
            uint tid = _threadId;
            if (tid != 0) PostThreadMessage(tid, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>Returns true to swallow the event.</summary>
    private bool HandleKey(int msg, in KBDLLHOOKSTRUCT k)
    {
        if (k.dwExtraInfo == Marker) return false;              // our own injection
        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
        bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
        uint vk = k.vkCode;
        bool isWin = vk == VK_LWIN || vk == VK_RWIN;
        if (down && !isWin && vk is not (VK_SHIFT or VK_LSHIFT or VK_RSHIFT)) _shiftWinVk = 0; // Shift+Win+S and the like
        long now = Environment.TickCount64;
        // Other software's input: leave alone unless opted in, except that it may not overtake the held keys (part of a
        // Win shortcut it sends isn't typing). While those are being sent it passes, opted in or not: it is one of
        // them, or what a remapping tool makes of one, and holding that again would never end.
        if ((k.flags & LLKHF_INJECTED) != 0 && (_sendingAhead || !_acceptInjected))
        {
            if (_sendingAhead || isWin) return false;
            if (IsLockRepeat(vk, down, now)) return true;
            if (down && _winPending && !_comboInjected && vk != VK_PACKET)
            {
                DropLostWin(now);
                // The key PowerToys makes of the one pressed with Win. Windows hasn't seen the Win we hold back, so the
                // shortcut would be lost and a plain letter typed.
                if (_winPending && IsPowerToysRemap(k)) return OnComboKey(k);
                // Any other program's key may be text typed for a hotkey with Win: with Win it could do anything, up to
                // locking the PC. Win was used for something, though, so releasing it doesn't open the menu.
                _comboConsumed |= _winPending;
            }
            return !IsKeyDown(VK_LWIN) && !IsKeyDown(VK_RWIN) && HoldTypedAhead(k, down);
        }

        if (down && _winPending) DropLostWin(now);

        if (isWin && down)
        {
            if (vk != _shiftWinVk || !IsKeyDown((int)vk)) _shiftWinVk = 0; // a new press
            if (_winPending)
            {
                if (vk == _pendingVk)
                {
                    // Auto-repeat of the held key.
                    if (!_comboInjected && !_winRepeats) { _winRepeats = true; _winSilenceMs = ReadWinSilenceLimit(); }
                    _lastWinEventTick = now;
                    return !_comboInjected;
                }
                // The other Win key while one is held: treat as a combination.
                return !_comboInjected && OnComboKey(k);
            }

            // Windows has this key down already (the key state is updated after the hooks): the press went to it,
            // with Ctrl or Alt held or a remote desktop in front, and this is its auto-repeat. It stays with
            // Windows. Held back from here on, Ctrl+Win with Ctrl released first would open the menu.
            if (IsKeyDown((int)vk)) return false;

            if (!_winKeyClassic || UiLooksHung(now) || ForegroundWantsWinKey() || ForegroundIsElevated(now)) return false;
            if (IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU)) return false;
            if (_shiftOpensWindows && IsKeyDown(VK_SHIFT))
            {
                _shiftWinVk = vk;
                return false;
            }
            if (_shiftWinVk != 0) return false; // it repeats, and Shift was released first

            _winPending = true;
            _pendingVk = vk;
            _comboInjected = false;
            _comboConsumed = false;
            _lastWinEventTick = now;
            _winSilenceMs = ReadWinSilenceLimit();
            // Diagnostics only (logged from the message loop): a callback that ran past LowLevelHooksTimeout was
            // skipped by Windows, so this Win down reached the shell anyway; the Win up handles that case.
            uint late = unchecked((uint)Environment.TickCount - k.time);
            if (late > SlowHookMs && late < 60000) PostToHookThread(WM_APP_SLOW, new IntPtr(late));
            return true;
        }

        if (isWin && up)
        {
            if (vk == _swallowWinUpVk && now < _swallowWinUpUntil) { _swallowWinUpVk = 0; return true; }
            if (vk == _shiftWinVk)
            {
                _shiftWinVk = 0;
                return OpenWindowsStart(vk);
            }
            if (_winPending && vk == _pendingVk)
            {
                bool combo = _comboInjected, consumed = _comboConsumed;
                _winPending = false;
                _comboInjected = false;
                _comboConsumed = false;
                if (combo) return false; // matches the Win down we injected
                // Without a mouse hook, Win + click/drag is only visible as a button still held.
                if (!consumed && _mouseHook == IntPtr.Zero && (IsKeyDown(0x01) || IsKeyDown(0x02) || IsKeyDown(0x04)))
                    consumed = true;
                // The key state is updated after the hooks, so here it still shows what Windows did with the Win
                // down. Down means Windows got it although we swallowed it: our callback ran past
                // LowLevelHooksTimeout (typically the first key after the process was idle and paged out) and
                // Windows passed the key on. The shell then reacts to a held Win (an auto-hide taskbar slides
                // in, focus moves), and swallowing this up would leave Win stuck down. Release it as a Win+key
                // chord, which opens nothing, and open the classic menu as asked.
                if (IsKeyDown((int)vk)) ReleaseLeakedWin(vk);
                if (!consumed) Post(HookRequest.ToggleFromKeyboard, default, track: true);
                return true;
            }
            return false;
        }

        // Any other key.
        if (_winPending)
            return down ? !_comboInjected && OnComboKey(k) : HoldTypedAhead(k, down);

        if (IsLockRepeat(vk, down, now)) return true;

        if (vk == VK_ESCAPE)
        {
            if (down)
            {
                if (_swallowEscUp && now - _escTick < StaleWinMs) { _escTick = now; return true; } // auto-repeat
                _swallowEscUp = false;
                if (_winKeyClassic && IsKeyDown(VK_CONTROL) && !IsKeyDown(VK_SHIFT) && !IsKeyDown(VK_MENU)
                    && !UiLooksHung(now) && !ForegroundWantsWinKey())
                {
                    _swallowEscUp = true;
                    _escTick = now;
                    Post(HookRequest.ToggleFromKeyboard, default, track: true);
                    return true;
                }
            }
            else if (up && _swallowEscUp)
            {
                _swallowEscUp = false;
                return true;
            }
        }
        return HoldTypedAhead(k, down);
    }

    /// <summary>L still held after Win+L repeats until the lock screen is up: that must not be typed into the app in front.</summary>
    private bool IsLockRepeat(uint vk, bool down, long now)
    {
        if (vk != 'L' || _lockRepeatTick == 0 || _winPending) return false;
        bool repeat = down && now - _lockRepeatTick < LockRepeatMs;
        _lockRepeatTick = repeat ? now : 0;
        return repeat;
    }

    /// <summary>PowerToys marks what it sends: 0x11 for a remapped key, 0x101 for a remapped shortcut.</summary>
    private static bool IsPowerToysRemap(in KBDLLHOOKSTRUCT k) => k.dwExtraInfo.ToInt64() is 0x11 or 0x101;

    /// <summary>
    /// People press Win and type at once, faster than any window can open. Those letters would go to the app in front:
    /// into a document, a chat, a terminal. So while the UI opens the menu, keys are held back, then sent to it in
    /// order. Also keys from other software: a remapping tool (PowerToys, AutoHotkey) swallows the real key and
    /// injects another, and a word must not end up in two windows because one of its letters is remapped.
    /// </summary>
    private bool HoldTypedAhead(in KBDLLHOOKSTRUCT k, bool down)
    {
        if (!_sendingAhead) // while sending, everything queues up behind
        {
            uint vk = k.vkCode;
            bool held = _typedAhead.Exists(h => h.vkCode == vk);
            // The auto-repeat of a key pressed before the menu was asked for (Ctrl held while clicking Start): the app
            // in front has its key-down. Held back, its key-up would be held back too, and lost with the other keys
            // when the menu doesn't get the focus: Windows would then take Ctrl for down until it is pressed again.
            if (down && !held && IsKeyDown((int)vk)) return false;
            bool waiting = Volatile.Read(ref _togglesPending) != 0;
            if (_typedAhead.Count == 0)
            {
                if (!down || !_opening || !waiting) return false;
                // The limit for holding keys: without it, a stuck UI would take the keyboard with it.
                _typeAheadTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, TypeAheadMs, IntPtr.Zero);
                if (_typeAheadTimer == UIntPtr.Zero) return false;
            }
            // The key-up of a key that went down before: the app that got the down needs it.
            if (!down && !held) return false;
            if (!down && !waiting) PostToHookThread(WM_APP_MENUREADY, IntPtr.Zero);
        }
        _typedAhead.Add(k);
        return true;
    }

    /// <summary>
    /// Hook thread: sends the held keys to the menu. When it doesn't have the focus (closed again, failed to open, not
    /// there after TypeAheadMs) they are dropped: retyping a word is a nuisance, "notepad" and Enter in a chat is harm.
    /// </summary>
    private void ReleaseTypedAhead()
    {
        if (_typedAhead.Count == 0 || _sendingAhead) return;
        if (!MenuHasFocus()) { DropTypedAhead(); return; }
        _sendingAhead = true;
        try
        {
            // More than one round when keys come in while SendInput waits for another program's keyboard hook. Never
            // without end: the keyboard is blocked meanwhile.
            for (int round = 0; _typedAhead.Count > 0 && round < 10; round++)
            {
                var keys = new List<KBDLLHOOKSTRUCT>(_typedAhead);
                foreach (var k in StillDown(_typedAhead)) keys.Add(k with { flags = k.flags | LLKHF_UP });
                _typedAhead.Clear();
                var inputs = keys.ConvertAll(Resend).ToArray();
                uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
                if (sent != inputs.Length && _injectErrors++ < 10)
                    LogLater($"SendInput(typed ahead) sent {sent} of {inputs.Length} events: {Marshal.GetLastWin32Error()}");
            }
        }
        catch (Exception ex) { if (_injectErrors++ < 10) LogLater("Sending keys to the menu failed", ex); }
        finally
        {
            DropTypedAhead(); // the timer, and after an error what is left
            _sendingAhead = false;
        }
    }

    private void DropTypedAhead()
    {
        if (_typeAheadTimer != UIntPtr.Zero) { KillTimer(IntPtr.Zero, _typeAheadTimer); _typeAheadTimer = UIntPtr.Zero; }
        _typedAhead.Clear();
    }

    private bool MenuHasFocus()
    {
        if (!_menuVisible) return false;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// The held keys whose key-up didn't come, last one first. It may never come (released while an elevated window had
    /// the focus), so each is sent with one: a Shift or Ctrl that stays down would garble everything typed afterwards.
    /// If the real key-up does come, it changes nothing.
    /// </summary>
    internal static List<KBDLLHOOKSTRUCT> StillDown(List<KBDLLHOOKSTRUCT> keys)
    {
        var down = new List<KBDLLHOOKSTRUCT>();
        foreach (var k in keys)
        {
            down.RemoveAll(d => d.vkCode == k.vkCode);
            if ((k.flags & LLKHF_UP) == 0) down.Insert(0, k);
        }
        return down;
    }

    /// <summary>Shift, Ctrl or Alt: the general codes and the left and right ones.</summary>
    internal static bool IsModifier(KBDLLHOOKSTRUCT k) => k.vkCode is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5;

    /// <summary>
    /// A held key as input to send. Another program's key keeps its own mark, or the remapping tool that sent it would
    /// remap it once more.
    /// </summary>
    private INPUT Resend(KBDLLHOOKSTRUCT k)
    {
        uint flags = ((k.flags & LLKHF_EXTENDED) != 0 ? KEYEVENTF_EXTENDEDKEY : 0) | ((k.flags & LLKHF_UP) != 0 ? KEYEVENTF_KEYUP : 0);
        // VK_PACKET carries a character, in place of the scan code.
        var i = k.vkCode == VK_PACKET ? MakeKey(0, (ushort)k.scanCode, flags | KEYEVENTF_UNICODE) : MakeKey((ushort)k.vkCode, (ushort)k.scanCode, flags);
        if ((k.flags & LLKHF_INJECTED) != 0) i.U.ki.dwExtraInfo = k.dwExtraInfo;
        return i;
    }

    /// <summary>
    /// The Win key-up can be missed: Windows doesn't call our hook while an elevated window has the focus (Win+3
    /// switches to Task Manager and Win is released there) or during a UAC prompt. Forgets a Win press that must
    /// have ended, so Start clicks, Ctrl+Esc and the taskbar wheel work again, and so a later key isn't replayed
    /// as Win+key with no Win up to follow, which would leave Win stuck. Nothing is sent: either Windows already
    /// saw the key-up (Win+key was replayed), or it never got the Win down.
    /// </summary>
    private void DropLostWin(long now)
    {
        if (!_winPending || !WinUpWasLost(_comboInjected, _comboInjected && IsKeyDown((int)_pendingVk),
                                          now - _lastWinEventTick, _winSilenceMs)) return;
        _winPending = false;
        _comboInjected = false;
        _comboConsumed = false;
        SyncMouseHookForWin();
    }

    /// <summary>
    /// Whether a Win key we think is held was released without the hook seeing it. After a replayed Win+key,
    /// Windows itself knows whether Win is down. Before that Windows was never told, and only the key's own
    /// auto-repeat shows that it is still held.
    /// </summary>
    internal static bool WinUpWasLost(bool comboInjected, bool winDownInWindows, long silentMs, long silenceLimitMs) =>
        comboInjected ? !winDownInWindows : silentMs > silenceLimitMs;

    /// <summary>
    /// How long a held Win key may send nothing. Tight on a keyboard known to auto-repeat it: a key typed after a
    /// lost key-up must not count as Win+key. Long when an accessibility setting stops or delays auto-repeat: there
    /// a slow Win+E would otherwise type a plain "e".
    /// </summary>
    /// <param name="keyboardDelay">SPI_GETKEYBOARDDELAY: 0 (about 250 ms) to 3 (about 1 s).</param>
    /// <param name="keysMayNotRepeat">Filter Keys or Sticky Keys is on.</param>
    /// <param name="winRepeats">This keyboard was seen auto-repeating a held Win key.</param>
    internal static long WinSilenceLimit(int keyboardDelay, bool keysMayNotRepeat, bool winRepeats) =>
        keysMayNotRepeat ? StaleWinNoRepeatMs
        : winRepeats ? Math.Min((Math.Clamp(keyboardDelay, 0, 3) + 1) * 250 + RepeatSlackMs, StaleWinMs)
        : StaleWinMs;

    private long ReadWinSilenceLimit()
    {
        try { return WinSilenceLimit(GetKeyboardDelay(), KeysMayNotRepeat(), _winRepeats); }
        catch { return StaleWinMs; }
    }

    /// <summary>
    /// A key went down while we were holding back the Win key: replay Win down followed by this key
    /// (in that order, in one SendInput) and swallow the original, so Win+X shortcuts keep working.
    /// </summary>
    private bool OnComboKey(in KBDLLHOOKSTRUCT k)
    {
        ReleaseTypedAhead(); // typed before this Win press: must not arrive later, as Win+key
        if (k.vkCode == 'L')
        {
            // Win+L cannot be synthesized; lock directly. The real Win up usually happens on the secure
            // desktop where we never see it, so forget the pending Win now and swallow a late up if it comes.
            try { LockWorkStation(); } catch { }
            _swallowWinUpVk = _pendingVk;
            _swallowWinUpUntil = Environment.TickCount64 + 1000;
            _lockRepeatTick = Environment.TickCount64;
            _winPending = false;
            _comboInjected = false;
            _comboConsumed = false;
            return true;
        }

        var inputs = new INPUT[2];
        inputs[0] = MakeKey((ushort)_pendingVk, (ushort)(_pendingVk == VK_LWIN ? 0x5B : 0x5C), KEYEVENTF_EXTENDEDKEY);
        inputs[1] = MakeKey((ushort)k.vkCode, (ushort)k.scanCode, (k.flags & LLKHF_EXTENDED) != 0 ? KEYEVENTF_EXTENDEDKEY : 0);
        // Another program's key keeps its own mark, or the remapping tool that sent it would remap it once more. Our hook
        // then sees the copy unmarked, before SendInput returns: the combination must count as replayed by then.
        if ((k.flags & LLKHF_INJECTED) != 0) inputs[1].U.ki.dwExtraInfo = k.dwExtraInfo;
        _comboInjected = true;
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            // Injection blocked (e.g. UIPI). Let the key through on its own; Win up will be swallowed silently.
            _comboInjected = false;
            _comboConsumed = true;
            return false;
        }
        return sent >= 2;
    }

    /// <summary>
    /// Keyboard hook, on a Win up whose down reached Windows despite being swallowed: an unassigned key in
    /// between makes the release a harmless Win+key chord instead of a lone Win press (which would open the
    /// Windows Start menu); then the Win up, so the key is not left logically held down.
    /// </summary>
    private void ReleaseLeakedWin(uint vk)
    {
        try
        {
            var inputs = new[]
            {
                MakeKey(VK_UNASSIGNED, 0, 0),
                MakeKey(VK_UNASSIGNED, 0, KEYEVENTF_KEYUP),
                MakeKey((ushort)vk, (ushort)(vk == VK_LWIN ? 0x5B : 0x5C), KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (_leakLogs++ < 10) PostToHookThread(WM_APP_SLOW, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>
    /// Keyboard hook, when Win is released after Shift+Win: Windows opens its Start menu for Win alone only. So this ends
    /// the press as a harmless chord and sends one without Shift. True when the release was sent along, too.
    /// </summary>
    private static bool OpenWindowsStart(uint vk)
    {
        ushort scan = (ushort)(vk == VK_LWIN ? 0x5B : 0x5C);
        var inputs = new List<INPUT>
        {
            MakeKey(VK_UNASSIGNED, 0, 0),
            MakeKey(VK_UNASSIGNED, 0, KEYEVENTF_KEYUP),
            MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
        };
        var held = new List<(ushort Vk, ushort Scan)>();
        if (IsKeyDown(VK_LSHIFT)) held.Add((VK_LSHIFT, 0x2A));
        if (IsKeyDown(VK_RSHIFT)) held.Add((VK_RSHIFT, 0x36));
        foreach (var s in held) inputs.Add(MakeKey(s.Vk, s.Scan, KEYEVENTF_KEYUP));
        inputs.Add(MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY));
        inputs.Add(MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP));
        foreach (var s in held) inputs.Add(MakeKey(s.Vk, s.Scan, 0)); // the fingers are still on them
        return SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) >= 3;
    }

    /// <summary>If the system believes Win is down because of our injection, release it.</summary>
    private void ReleaseInjectedWin()
    {
        try
        {
            if (_winPending && _comboInjected)
            {
                var up = new[] { MakeKey((ushort)_pendingVk, (ushort)(_pendingVk == VK_LWIN ? 0x5B : 0x5C), KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP) };
                SendInput(1, up, Marshal.SizeOf<INPUT>());
            }
        }
        catch { }
        _winPending = false;
        _comboInjected = false;
        _comboConsumed = false;
    }

    private void ResetKeyState()
    {
        ReleaseInjectedWin();
        ReleaseTypedAhead();
        _swallowEscUp = false;
    }

    // ------------------------------------------------------------------------------------------
    // Mouse

    private unsafe IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        _mouseSeen = (uint)Environment.TickCount;
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (msg == WM_MOUSEMOVE)
            {
                if (_startButtonClassic)
                {
                    try { _locator.NotePointer(((MSLLHOOKSTRUCT*)lParam)->pt); }
                    catch { }
                }
            }
            else
            {
                try
                {
                    var m = *(MSLLHOOKSTRUCT*)lParam;
                    if (HandleMouse(msg, m)) return new IntPtr(1);
                }
                catch (Exception ex)
                {
                    _swallowLUp = false;
                    _swallowMUp = false;
                    _wheelAccum = 0;
                    if (_errorCount++ < 20) LogLater("Mouse hook error", ex);
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private bool HandleMouse(int msg, in MSLLHOOKSTRUCT m)
    {
        if (m.dwExtraInfo == Marker || ((m.flags & LLMHF_INJECTED) != 0 && !_acceptInjected)) return false;
        long now = Environment.TickCount64;
        if (_winPending) DropLostWin(now);

        bool anyDown = msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN;
        if (anyDown) _shiftWinVk = 0;
        if (anyDown && _winPending && !_comboInjected)
            _comboConsumed = true; // Win + click: do not open the menu on Win up

        // Mouse input promoted from touch/pen carries this signature. The taskbar handles touch through
        // pointer messages, so swallowing the promoted click would open both menus: leave touch to Windows.
        bool fromTouchOrPen = ((long)m.dwExtraInfo & 0xFFFFFF00) == 0xFF515700;

        // Taskbar volume. The horizontal wheel (WM_MOUSEHWHEEL) is never touched.
        if (msg == WM_MOUSEWHEEL)
            return HandleWheel(m, now);
        if (msg == WM_MBUTTONDOWN)
        {
            if (_middleClickMute && !_winPending && !fromTouchOrPen && IsVolumeTarget(m.pt, now, trayOnly: true))
            {
                _swallowMUp = true;
                _swallowMUpSince = now;
                if (MenuVisible) Post(HookRequest.OutsideClick, m.pt, track: false); // same as any other outside click
                return true;
            }
            // A middle-down we pass on: forget any earlier swallowed down whose up never came (elevated window,
            // secure desktop), or this click's up would be swallowed and mute instead.
            _swallowMUp = false;
        }
        else if (msg == WM_MBUTTONUP && _swallowMUp)
        {
            _swallowMUp = false;
            if (now - _swallowMUpSince >= StaleMouseUpMs) return false;
            PostToHookThread(WM_APP_MUTE, IntPtr.Zero);
            return true;
        }

        if (msg == WM_LBUTTONDOWN)
        {
            // A new press ends the last one. If that one's up never came (released over an elevated window), this
            // one's up would be swallowed instead, and a drag would never end.
            _swallowLUp = false;
            // A second press while one is held (a quick double click): the first one is dropped (its down and
            // up never reached anything), this one is judged on its own.
            if (_held) DropHeldClick();
            if (_startButtonClassic && !_winPending && !fromTouchOrPen
                && !(_shiftOpensWindows && IsKeyDown(VK_SHIFT))
                && !UiLooksHung(now))
            {
                var hit = _locator.Classify(m.pt);
                if (hit == StartHit.Yes)
                {
                    _swallowLUp = true;
                    _swallowLUpSince = now;
                    Post(HookRequest.ToggleFromMouse, m.pt, track: true);
                    return true;
                }
                if (hit == StartHit.Unsure && HoldClick(m.pt)) return true;
            }
        }
        else if (msg == WM_LBUTTONUP && _held)
        {
            _heldUp = true;
            return true;
        }
        else if (msg == WM_LBUTTONUP && _swallowLUp)
        {
            _swallowLUp = false;
            return now - _swallowLUpSince < StaleMouseUpMs;
        }

        if (anyDown && MenuVisible)
            Post(HookRequest.OutsideClick, m.pt, track: false);
        return false;
    }

    // ------------------------------------------------------------------------------------------
    // Clicks next to a Start button that may have moved (hook thread only)

    /// <summary>
    /// Mouse hook: swallows the press and asks UI Automation (thread pool) whether it is on the Start button.
    /// The answer, or a timeout, comes back through this thread's message loop (<see cref="ResolveHeldClick"/>).
    /// </summary>
    private bool HoldClick(POINT pt)
    {
        int seq = unchecked(_heldSeq + 1);
        uint tid = _threadId;
        if (tid == 0) return false;
        if (!_locator.VerifyAsync(pt, start =>
            {
                try { PostThreadMessage(tid, WM_APP_VERIFIED, new IntPtr(seq), new IntPtr(start ? 1 : 0)); }
                catch { }
            }))
            return false;
        _heldSeq = seq;
        _held = true;
        _heldUp = false;
        _heldPt = pt;
        if (_heldTimer != UIntPtr.Zero) KillTimer(IntPtr.Zero, _heldTimer);
        _heldTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, VerifyTimeoutMs, IntPtr.Zero);
        return true;
    }

    /// <summary>Message loop: the held click was on the Start button (open the menu) or not (give it to Windows).</summary>
    private void ResolveHeldClick(bool start)
    {
        if (_heldTimer != UIntPtr.Zero) { KillTimer(IntPtr.Zero, _heldTimer); _heldTimer = UIntPtr.Zero; }
        if (!_held) return;
        _held = false;
        long now = Environment.TickCount64;
        if (start)
        {
            if (!_heldUp) { _swallowLUp = true; _swallowLUpSince = now; }
            Post(HookRequest.ToggleFromMouse, _heldPt, track: true);
            return;
        }
        // Replay it (marked, so this hook lets it through). The button-up, if it has not come yet, passes normally.
        // The hook gets the button after "swap left and right" was applied, SendInput the one before it: ask for the
        // physical button, or left-handed users would get a right click. And the click belongs where it was made: if
        // the pointer has moved on meanwhile, go back for it and return (also right for a drag that has started).
        try
        {
            bool swapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
            bool moved = GetCursorPos(out var cur) && (cur.X != _heldPt.X || cur.Y != _heldPt.Y);
            var inputs = new List<INPUT>(4);
            if (moved) inputs.Add(MakeMouseMove(_heldPt));
            inputs.Add(MakeMouse(swapped ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN));
            if (_heldUp) inputs.Add(MakeMouse(swapped ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP));
            if (moved) inputs.Add(MakeMouseMove(cur));
            uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
            if (sent != inputs.Count && _injectErrors++ < 10)
                LogLater($"SendInput(click) sent {sent} of {inputs.Count} events: {Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) { if (_injectErrors++ < 10) LogLater("Replaying a click failed", ex); }
        if (MenuVisible) Post(HookRequest.OutsideClick, _heldPt, track: false);
    }

    /// <summary>Forgets a held click without replaying it (nothing reached Windows, so nothing is left pressed).</summary>
    private void DropHeldClick()
    {
        if (_heldTimer != UIntPtr.Zero) { KillTimer(IntPtr.Zero, _heldTimer); _heldTimer = UIntPtr.Zero; }
        _held = false;
        _heldUp = false;
    }

    private static INPUT MakeMouse(uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags, dwExtraInfo = Marker } },
    };

    /// <summary>Moves the pointer to a screen position (physical pixels, any monitor).</summary>
    private static INPUT MakeMouseMove(POINT pt)
    {
        var i = MakeMouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
        i.U.mi.dx = ToAbsolute(pt.X, GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_CXVIRTUALSCREEN));
        i.U.mi.dy = ToAbsolute(pt.Y, GetSystemMetrics(SM_YVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        return i;
    }

    /// <summary>
    /// A pixel as SendInput's absolute coordinate (0..65535 across the virtual screen). Rounded up, because Windows
    /// rounds down when it converts back.
    /// </summary>
    internal static int ToAbsolute(int pixel, int origin, int size) =>
        size <= 0 ? 0 : (int)(((long)(pixel - origin) * 65536 + size - 1) / size);

    /// <summary>
    /// Watchdog tick (every few seconds, hook thread): runs the hooks' decision code once with an input nobody
    /// acts on. When Windows has paged out an idle EzShell, this pages that code (and the window
    /// manager calls it makes) back in within seconds, so the first real key press is not answered so late that
    /// Windows gives up on the hook (LowLevelHooksTimeout) and handles the Win key itself.
    /// </summary>
    private void WarmHookPaths()
    {
        if (_winPending || _held || _swallowEscUp || _typedAhead.Count > 0) return;
        try
        {
            long now = Environment.TickCount64;
            var k = new KBDLLHOOKSTRUCT { vkCode = VK_UNASSIGNED };
            HandleKey(WM_KEYUP, k); // not Win, not Esc, nothing pending: only reads state
            _ = UiLooksHung(now) | ForegroundWantsWinKey() | ForegroundIsElevated(now) | IsKeyDown(VK_CONTROL);
            if (_mouseHook != IntPtr.Zero && _startButtonClassic)
                _ = _locator.Classify(new POINT(int.MinValue / 2, int.MinValue / 2)); // on no taskbar
        }
        catch { }
    }

    // ------------------------------------------------------------------------------------------
    // Taskbar volume (hook thread only)

    /// <summary>Wheel over the taskbar: swallow it and turn whole notches into volume steps.</summary>
    private bool HandleWheel(in MSLLHOOKSTRUCT m, long now)
    {
        var mode = (WheelVolumeMode)_wheelMode;
        if (mode == WheelVolumeMode.Off || _winPending) return false;
        if (!IsVolumeTarget(m.pt, now, trayOnly: mode == WheelVolumeMode.TrayArea)) return false;

        int delta = unchecked((short)(m.mouseData >> 16));
        if (delta == 0) return true;
        // Forget a stale or opposite-direction remainder so a direction change reacts on the first notch.
        if (now - _wheelTick > WheelResetMs || (_wheelAccum != 0 && Math.Sign(delta) != Math.Sign(_wheelAccum)))
            _wheelAccum = 0;
        _wheelTick = now;
        _wheelAccum += delta;
        int steps = _wheelAccum / WHEEL_DELTA; // truncates toward zero for both directions
        _wheelAccum -= steps * WHEEL_DELTA;
        if (steps != 0)
            PostToHookThread(WM_APP_VOLUME, new IntPtr(Math.Clamp(steps, -MaxVolumeSteps, MaxVolumeSteps)));
        return true;
    }

    /// <summary>
    /// True when the point is on a shown taskbar (optionally: its tray/clock part; on a secondary taskbar its
    /// clock end), no window covers that taskbar, and injected keys would reach their target (foreground not
    /// elevated).
    /// Uses window rectangles only: no window messages, so a hung Explorer cannot stall the hook.
    /// </summary>
    private bool IsVolumeTarget(POINT pt, long now, bool trayOnly)
    {
        if (!TryTaskbarAt(pt, now, out IntPtr bar, out RECT rect)) return false;
        if (!IsBarShown(bar, rect)) return false;
        if (trayOnly && !IsInTrayArea(pt, bar, rect)) return false;
        if (StartButtonLocator.IsTaskbarCovered(pt, bar)) return false;
        if (ForegroundIsElevated(now)) return false;
        return true;
    }

    private bool TryTaskbarAt(POINT pt, long now, out IntPtr bar, out RECT rect)
    {
        bar = IntPtr.Zero;
        rect = default;
        RefreshBars(now);
        foreach (var h in _bars)
        {
            if (!IsWindowVisible(h) || !GetWindowRect(h, out var r) || r.IsEmpty || !r.Contains(pt)) continue;
            bar = h;
            rect = r;
            return true;
        }
        return false;
    }

    /// <summary>Caches the taskbar windows for a couple of seconds (and re-finds them after Explorer restarts).</summary>
    private void RefreshBars(long now)
    {
        bool stale = now - _barsTick > BarCacheMs;
        if (!stale)
            foreach (var h in _bars)
                if (!IsWindow(h)) { stale = true; break; }
        if (!stale) return;
        _barsTick = now;

        var list = new List<IntPtr>(4);
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) list.Add(tray);
        _trayNotify = tray != IntPtr.Zero ? FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null) : IntPtr.Zero;
        IntPtr sec = IntPtr.Zero;
        for (int guard = 0; guard < 16; guard++)
        {
            sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null);
            if (sec == IntPtr.Zero) break;
            list.Add(sec);
        }
        _bars = list.ToArray();
    }

    /// <summary>False while an auto-hide taskbar is slid off screen (only a thin strip shows).</summary>
    private static bool IsBarShown(IntPtr bar, RECT rect)
    {
        IntPtr mon = MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST);
        if (!TryGetMonitorInfo(mon, out var mi)) return true;
        var m = mi.rcMonitor;
        int w = Math.Min(rect.Right, m.Right) - Math.Max(rect.Left, m.Left);
        int h = Math.Min(rect.Bottom, m.Bottom) - Math.Max(rect.Top, m.Top);
        if (w <= 0 || h <= 0) return false;
        // Horizontal bar: most of its height must be on the monitor; vertical bar: most of its width.
        return rect.Width >= rect.Height ? h * 10 >= rect.Height * 6 : w * 10 >= rect.Width * 6;
    }

    /// <summary>
    /// The notification area / clock: the TrayNotifyWnd child of the primary taskbar when it has a sane
    /// rectangle, else (Windows 11 XAML taskbar, secondary taskbars) the far ~30% of the bar, on the left
    /// for right-to-left layouts.
    /// </summary>
    private bool IsInTrayArea(POINT pt, IntPtr bar, RECT rect)
    {
        bool horizontal = rect.Width >= rect.Height;
        IntPtr tn = _trayNotify;
        if (tn != IntPtr.Zero && IsWindowVisible(tn) && GetWindowRect(tn, out var t) && !t.IsEmpty
            && GetAncestor(tn, GA_ROOT) == bar
            && t.Left < rect.Right && t.Right > rect.Left && t.Top < rect.Bottom && t.Bottom > rect.Top)
        {
            int len = horizontal ? t.Width : t.Height;
            int barLen = horizontal ? rect.Width : rect.Height;
            if (len >= 16 && len * 10 < barLen * 8)
                return horizontal ? pt.X >= t.Left && pt.X < t.Right : pt.Y >= t.Top && pt.Y < t.Bottom;
        }

        // Fallback (Windows 11's XAML tray has no usable child window): the end of the bar, capped at about the
        // real tray's width, so app buttons on a busy centred taskbar never fall inside it.
        uint dpi = GetDpiForWindow(bar);
        if (dpi == 0) dpi = 96;
        int cap = (int)(320 * dpi / 96);
        if (!horizontal)
            return pt.Y >= rect.Bottom - Math.Min(rect.Height * 3 / 10, cap);
        bool rtl = (GetWindowLongPtr(bar, GWL_EXSTYLE).ToInt64() & WS_EX_LAYOUTRTL) != 0;
        int part = Math.Min(rect.Width * 3 / 10, cap);
        return rtl ? pt.X < rect.Left + part : pt.X >= rect.Right - part;
    }

    private void PostToHookThread(uint message, IntPtr wParam)
    {
        try
        {
            if (!PostThreadMessage(_threadId, message, wParam, IntPtr.Zero) && _injectErrors++ < 10)
                LogLater($"PostThreadMessage(volume) failed: {Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex)
        {
            if (_injectErrors++ < 10) LogLater("Posting a volume request failed", ex);
        }
    }

    /// <summary>Hook thread message loop (never inside a hook callback): presses volume up/down.</summary>
    private void InjectVolumeSteps(int steps)
    {
        if (steps == 0) return;
        InjectVolumeKey(steps > 0 ? VK_VOLUME_UP : VK_VOLUME_DOWN, Math.Min(Math.Abs(steps), MaxVolumeSteps));
    }

    /// <summary>Presses and releases a volume key <paramref name="count"/> times (marked, so our hook ignores it).</summary>
    private void InjectVolumeKey(int vk, int count)
    {
        try
        {
            ushort scan = vk switch { VK_VOLUME_UP => 0x30, VK_VOLUME_DOWN => 0x2E, _ => 0x20 };
            var inputs = new INPUT[count * 2];
            for (int i = 0; i < count; i++)
            {
                inputs[2 * i] = MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY);
                inputs[2 * i + 1] = MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP);
            }
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
            {
                if (_injectErrors++ < 10)
                    LogLater($"SendInput(volume) sent {sent} of {inputs.Length} events: {Marshal.GetLastWin32Error()}");
                // Never leave a volume key logically held down.
                if (sent % 2 == 1)
                    SendInput(1, new[] { MakeKey((ushort)vk, scan, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP) }, Marshal.SizeOf<INPUT>());
            }
        }
        catch (Exception ex)
        {
            if (_injectErrors++ < 10) LogLater("Injecting a volume key failed", ex);
        }
    }

    // ------------------------------------------------------------------------------------------

    private void Post(HookRequest request, POINT pt, bool track)
    {
        if (track)
        {
            Interlocked.CompareExchange(ref _requestPostedTick, Environment.TickCount64, 0);
            bool first = Interlocked.Increment(ref _togglesPending) == 1;
            // The second click of a double click on Start does nothing (StartMenuController ignores it).
            if (first) _opening = !_menuVisible;
            else if (request != HookRequest.ToggleFromMouse) _opening = !_opening;
            if (!_opening) DropTypedAhead(); // typed for the menu that this request closes, so not for the app behind it
        }
        try { _post(request, pt); }
        catch (Exception ex) { if (_errorCount++ < 20) LogLater("Posting hook request failed", ex); }
    }

    /// <summary>
    /// Remote desktop and virtual machine windows send the Win key to the other PC: leave it alone. Known by window
    /// class (Remote Desktop, VMware), else by program: Hyper-V, a VirtualBox machine (not its manager), Citrix
    /// desktops (not single published apps, which use this PC's Win key) and Parsec.
    /// </summary>
    private bool ForegroundWantsWinKey()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (GetClassName(fg) is "TscShellContainerClass" or "VMUIFrame" or "VMwareUnityHostWndClass") return true;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        long now = Environment.TickCount64;
        if (pid == _guestPid && now - _guestTick < GuestCacheMs) return _guestResult;
        _guestResult = IsGuestProgram(GetProcessPath(pid));
        _guestPid = pid;
        _guestTick = now;
        return _guestResult;
    }

    internal static bool IsGuestProgram(string? path) =>
        path?[(path.LastIndexOf('\\') + 1)..].ToLowerInvariant() is "vmconnect.exe" or "virtualboxvm.exe" or "cdviewer.exe" or "parsecd.exe";

    /// <summary>
    /// SendInput into a higher-integrity window is silently dropped (UIPI), so Win+key replays would be lost.
    /// When an elevated window has focus, leave the Win key to Windows. Result cached per PID for 2 s.
    /// </summary>
    private bool ForegroundIsElevated(long now)
    {
        try
        {
            // An elevated EzShell can inject into any window. Also never treat our own window (the open
            // classic menu) as foreign, or Win could not close the menu when we run elevated.
            if (s_selfElevated.Value) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
            if (pid == _elevatedPid && now - _elevatedTick < 2000) return _elevatedResult;

            bool elevated = true; // can't open it => assume higher integrity
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try { elevated = IsTokenElevated(h); }
                finally { CloseHandle(h); }
            }
            _elevatedPid = pid; _elevatedTick = now; _elevatedResult = elevated;
            return elevated;
        }
        catch { return false; }
    }

    private static readonly Lazy<bool> s_selfElevated = new(() =>
    {
        try { return IsTokenElevated(GetCurrentProcess()); }
        catch { return false; }
    });

    /// <summary>True if the process token is elevated; true as well when the token cannot be queried.</summary>
    private static bool IsTokenElevated(IntPtr process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY, out IntPtr tok)) return true;
        try { return GetTokenInformation(tok, TokenElevation, out int e, 4, out _) && e != 0; }
        finally { CloseHandle(tok); }
    }

    private bool UiLooksHung(long now)
    {
        long t = Interlocked.Read(ref _requestPostedTick);
        return t != 0 && now - t > UiHungMs;
    }

    private static INPUT MakeKey(ushort vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, time = 0, dwExtraInfo = Marker },
        },
    };

    /// <summary>Presses and releases the Win key (marked, so our hook ignores it): opens the Windows Start menu.</summary>
    public static void SendWindowsStartPress()
    {
        try
        {
            var inputs = new[]
            {
                MakeKey(VK_LWIN, 0x5B, KEYEVENTF_EXTENDEDKEY),
                MakeKey(VK_LWIN, 0x5B, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch (Exception ex) { Log.Error("SendWindowsStartPress failed", ex); }
    }

    /// <summary>Presses Esc (marked) in whatever has the focus.</summary>
    public static void SendEscape()
    {
        var press = new[] { MakeKey(VK_ESCAPE, 0x01, 0), MakeKey(VK_ESCAPE, 0x01, KEYEVENTF_KEYUP) };
        SendInput((uint)press.Length, press, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Holds Alt (marked) around an action; used to unlock SetForegroundWindow.</summary>
    public static void WithAltTap(Action action)
    {
        try
        {
            SendInput(1, new[] { MakeKey(VK_MENU, 0x38, 0) }, Marshal.SizeOf<INPUT>());
            action();
        }
        finally
        {
            // A lone Alt press+release activates the menu bar / ribbon key tips of whichever window has focus
            // (the previous app when SetForegroundWindow still failed). An unassigned key in between turns it
            // into a harmless "Alt+key" chord that no app reacts to.
            try
            {
                var tail = new[]
                {
                    MakeKey(VK_UNASSIGNED, 0, 0),
                    MakeKey(VK_UNASSIGNED, 0, KEYEVENTF_KEYUP),
                    MakeKey(VK_MENU, 0x38, KEYEVENTF_KEYUP),
                };
                SendInput((uint)tail.Length, tail, Marshal.SizeOf<INPUT>());
            }
            catch { }
        }
    }
}
