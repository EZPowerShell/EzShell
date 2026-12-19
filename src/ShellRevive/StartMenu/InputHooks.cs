using System.Runtime.InteropServices;
using ShellRevive.Core;
using static ShellRevive.StartMenu.Native;

namespace ShellRevive.StartMenu;

/// <summary>What the hooks ask the UI thread to do.</summary>
internal enum HookRequest
{
    ToggleFromKeyboard,
    ToggleFromMouse,
    OutsideClick,
}

/// <summary>
/// Low-level keyboard and mouse hooks on a dedicated thread with its own message loop.
/// Intercepts a lone Win key press (and Ctrl+Esc) and left clicks on the taskbar Start button.
/// All state below the "hook thread only" marker is touched exclusively by the hook thread.
/// </summary>
internal sealed class InputHooks : IDisposable
{
    /// <summary>dwExtraInfo stamped on every event we inject so our own hook lets it through.</summary>
    public static readonly IntPtr Marker = new(0x53525631); // "SRV1"

    private const long StaleWinMs = 1500;     // no Win event for this long while "pending" => assume we lost the key-up
    private const long UiHungMs = 2000;       // UI did not handle a request in this time => let Windows handle Win
    private const long StaleMouseUpMs = 5000;
    private const uint WatchdogMs = 5000;     // how often the hook thread checks that its hooks are still alive
    private const int HookDeadMs = 2000;      // input newer than this that neither hook saw => hooks were removed

    private readonly Action<HookRequest, POINT> _post;
    private readonly StartButtonLocator _locator;
    private readonly object _gate = new();

    // Configuration (written by UI thread, read by hook thread).
    private volatile bool _winKeyClassic;
    private volatile bool _startButtonClassic;
    private volatile bool _shiftOpensWindows;

    /// <summary>Set by the UI thread while the classic menu is shown.</summary>
    public volatile bool MenuVisible;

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
    private int _reinstallCount;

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
    }

    /// <summary>The UI thread calls this after it handled a request (liveness check).</summary>
    public void AckRequest() => Interlocked.Exchange(ref _requestPostedTick, 0);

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
                Name = "ShellRevive input hooks",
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
                Log.Warn("Input hooks are not installed; the Win key and Start button keep their Windows behavior");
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
                    CheckHooksAlive();
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Hook thread crashed", ex);
            try { ready.Set(); } catch { }
        }
        finally
        {
            if (timer != UIntPtr.Zero) KillTimer(IntPtr.Zero, timer);
            ReleaseInjectedWin();
            RemoveHooks();
        }
    }

    private void SetHooks()
    {
        IntPtr hMod = GetModuleHandle(null);
        _kbSeen = _mouseSeen = (uint)Environment.TickCount;
        _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc!, hMod, 0);
        if (_kbHook == IntPtr.Zero) Log.Warn($"SetWindowsHookEx(WH_KEYBOARD_LL) failed: {Marshal.GetLastWin32Error()}");
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, hMod, 0);
        if (_mouseHook == IntPtr.Zero) Log.Warn($"SetWindowsHookEx(WH_MOUSE_LL) failed: {Marshal.GetLastWin32Error()}");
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

    private void CheckHooksAlive()
    {
        try
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref lii)) return;
            if ((int)(lii.dwTime - _kbSeen) <= HookDeadMs || (int)(lii.dwTime - _mouseSeen) <= HookDeadMs) { _missStreak = 0; return; }
            // Low-level hooks never see input aimed at an elevated window or the secure desktop (UAC prompt,
            // lock screen: no foreground window), while GetLastInputInfo still advances. That isn't a dead hook.
            if (GetForegroundWindow() == IntPtr.Zero || ForegroundIsElevated(Environment.TickCount64)) { _missStreak = 0; return; }
            // Require two consecutive misses so one unlucky sample doesn't reset state.
            if (++_missStreak < 2) return;
            _missStreak = 0;
            // Win is held (auto-repeat keeps _lastWinEventTick fresh): don't pull the rug out mid-press.
            if (_winPending && Environment.TickCount64 - _lastWinEventTick < StaleWinMs) return;

            if (_reinstallCount++ < 20) Log.Warn("Input hooks stopped receiving input (removed by Windows?); re-installing them");
            ResetKeyState();
            _swallowLUp = false;
            RemoveHooks();
            SetHooks();
        }
        catch (Exception ex)
        {
            if (_errorCount++ < 20) Log.Error("Hook watchdog failed", ex);
        }
    }

    // ------------------------------------------------------------------------------------------
    // Keyboard

    private unsafe IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        _kbSeen = (uint)Environment.TickCount;
        if (nCode >= 0)
        {
            try
            {
                var k = *(KBDLLHOOKSTRUCT*)lParam;
                if (HandleKey((int)wParam, k)) return new IntPtr(1);
            }
            catch (Exception ex)
            {
                ResetKeyState();
                if (_errorCount++ < 20) Log.Error("Keyboard hook error", ex);
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>Returns true to swallow the event.</summary>
    private bool HandleKey(int msg, in KBDLLHOOKSTRUCT k)
    {
        if (k.dwExtraInfo == Marker) return false;              // our own injection
        if ((k.flags & LLKHF_INJECTED) != 0) return false;       // other software's input: never interfere

        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
        bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
        uint vk = k.vkCode;
        bool isWin = vk == VK_LWIN || vk == VK_RWIN;
        long now = Environment.TickCount64;

        if (isWin && down)
        {
            if (_winPending)
            {
                if (vk == _pendingVk)
                {
                    if (now - _lastWinEventTick <= StaleWinMs)
                    {
                        // Auto-repeat of the held key.
                        _lastWinEventTick = now;
                        return !_comboInjected;
                    }
                    // We never saw the key-up (e.g. secure desktop switch). Start over.
                    ResetKeyState();
                }
                else
                {
                    // The other Win key while one is held: treat as a combination.
                    return OnComboKey(k);
                }
            }

            if (!_winKeyClassic || UiLooksHung(now) || ForegroundWantsWinKey() || ForegroundIsElevated(now)) return false;
            if (IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU)) return false;
            if (_shiftOpensWindows && IsKeyDown(VK_SHIFT)) return false;

            _winPending = true;
            _pendingVk = vk;
            _comboInjected = false;
            _comboConsumed = false;
            _lastWinEventTick = now;
            return true;
        }

        if (isWin && up)
        {
            if (vk == _swallowWinUpVk && now < _swallowWinUpUntil) { _swallowWinUpVk = 0; return true; }
            if (_winPending && vk == _pendingVk)
            {
                bool combo = _comboInjected, consumed = _comboConsumed;
                _winPending = false;
                _comboInjected = false;
                _comboConsumed = false;
                if (combo) return false; // matches the Win down we injected
                if (!consumed) Post(HookRequest.ToggleFromKeyboard, default, track: true);
                return true;
            }
            return false;
        }

        // Any other key.
        if (_winPending)
        {
            if (down && !_comboInjected)
            {
                if (now - _lastWinEventTick > StaleWinMs)
                {
                    // Win was probably released without us seeing it; forget it.
                    ResetKeyState();
                    return false;
                }
                return OnComboKey(k);
            }
            return false;
        }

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
        return false;
    }

    /// <summary>
    /// A key went down while we were holding back the Win key: replay Win down followed by this key
    /// (in that order, in one SendInput) and swallow the original, so Win+X shortcuts keep working.
    /// </summary>
    private bool OnComboKey(in KBDLLHOOKSTRUCT k)
    {
        if (k.vkCode == 'L')
        {
            // Win+L cannot be synthesized; lock directly. The real Win up usually happens on the secure
            // desktop where we never see it, so forget the pending Win now and swallow a late up if it comes.
            try { LockWorkStation(); } catch { }
            _swallowWinUpVk = _pendingVk;
            _swallowWinUpUntil = Environment.TickCount64 + 1000;
            _winPending = false;
            _comboInjected = false;
            _comboConsumed = false;
            return true;
        }

        var inputs = new INPUT[2];
        inputs[0] = MakeKey((ushort)_pendingVk, (ushort)(_pendingVk == VK_LWIN ? 0x5B : 0x5C), KEYEVENTF_EXTENDEDKEY);
        inputs[1] = MakeKey((ushort)k.vkCode, (ushort)k.scanCode, (k.flags & LLKHF_EXTENDED) != 0 ? KEYEVENTF_EXTENDEDKEY : 0);
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            // Injection blocked (e.g. UIPI). Let the key through on its own; Win up will be swallowed silently.
            _comboConsumed = true;
            return false;
        }
        _comboInjected = true;
        return sent >= 2;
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
            if (msg != WM_MOUSEMOVE)
            {
                try
                {
                    var m = *(MSLLHOOKSTRUCT*)lParam;
                    if (HandleMouse(msg, m)) return new IntPtr(1);
                }
                catch (Exception ex)
                {
                    _swallowLUp = false;
                    if (_errorCount++ < 20) Log.Error("Mouse hook error", ex);
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private bool HandleMouse(int msg, in MSLLHOOKSTRUCT m)
    {
        if (m.dwExtraInfo == Marker || (m.flags & LLMHF_INJECTED) != 0) return false;
        long now = Environment.TickCount64;

        bool anyDown = msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN;
        if (anyDown && _winPending && !_comboInjected)
            _comboConsumed = true; // Win + click: do not open the menu on Win up

        // Mouse input promoted from touch/pen carries this signature. The taskbar handles touch through
        // pointer messages, so swallowing the promoted click would open both menus: leave touch to Windows.
        bool fromTouchOrPen = ((long)m.dwExtraInfo & 0xFFFFFF00) == 0xFF515700;

        if (msg == WM_LBUTTONDOWN)
        {
            if (_startButtonClassic && !_winPending && !fromTouchOrPen
                && !(_shiftOpensWindows && IsKeyDown(VK_SHIFT))
                && !UiLooksHung(now)
                && _locator.HitTest(m.pt))
            {
                _swallowLUp = true;
                _swallowLUpSince = now;
                Post(HookRequest.ToggleFromMouse, m.pt, track: true);
                return true;
            }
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

    private void Post(HookRequest request, POINT pt, bool track)
    {
        if (track) Interlocked.CompareExchange(ref _requestPostedTick, Environment.TickCount64, 0);
        try { _post(request, pt); }
        catch (Exception ex) { if (_errorCount++ < 20) Log.Error("Posting hook request failed", ex); }
    }

    /// <summary>Remote desktop / VM windows forward the Win key to the guest: leave it alone.</summary>
    private static bool ForegroundWantsWinKey()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        string cls = GetClassName(fg);
        return cls == "TscShellContainerClass" || cls == "VMUIFrame" || cls == "VMwareUnityHostWndClass";
    }

    /// <summary>
    /// SendInput into a higher-integrity window is silently dropped (UIPI), so Win+key replays would be lost.
    /// When an elevated window has focus, leave the Win key to Windows. Result cached per PID for 2 s.
    /// </summary>
    private bool ForegroundIsElevated(long now)
    {
        try
        {
            // An elevated ShellRevive can inject into any window. Also never treat our own window (the open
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
