using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EzShell.Core;
using static EzShell.StartMenu.Native;

namespace EzShell.StartMenu;

/// <summary>The classic two-column Start menu window (code-only WPF).</summary>
internal sealed class StartMenuWindow : Window
{
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_KEYMENU = 0xF100;
    private const int WM_SYSCOLORCHANGE = 0x0015;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_THEMECHANGED = 0x031A;

    private enum View { Main, AllPrograms, Search }

    private sealed class FolderState
    {
        public FolderState(FolderNode node, StackPanel panel, int depth) { Node = node; Panel = panel; Depth = depth; }
        public FolderNode Node { get; }
        public StackPanel Panel { get; }
        public int Depth { get; }
        public bool Built { get; set; }
        public bool Expanded { get; set; }
    }

    private enum RowContext { Pinned, Recent, Other }

    private readonly AppSettings _settings;
    private readonly AppIndex _index;
    private readonly IconLoader _icons;
    private readonly RecentPrograms _recents;
    private readonly StartButtonLocator _locator;
    private readonly Action<bool> _visibilityChanged;
    /// <summary>Called after the idle trim released the menu's caches; the app's MemoryTrimmer does the GC part.</summary>
    private readonly Action? _contentsReleased;
    private readonly DispatcherTimer _hoverTimer;
    /// <summary>One-shot: fires a while after the menu closed to give memory back (TrimMemoryWhenIdle).</summary>
    private readonly DispatcherTimer _trimTimer;
    private static readonly TimeSpan TrimAfter = TimeSpan.FromMinutes(2);
    /// <summary>The menu's contents are built on the first open, not when the (hidden) window is created.</summary>
    private bool _built;
    /// <summary>Pinned/recent rows need rebuilding before the next open (index, recents or settings changed).</summary>
    private bool _mainDirty = true;
    private long _mainBuiltTick;
    /// <summary>Icons were released by a trim: re-request the kept rows' icons on the next open.</summary>
    private bool _iconsReleased;
    /// <summary>Settings changed while hidden: rebuild the contents on the next open.</summary>
    private bool _needsRebuild;
    private Grid _searchHost = null!;

    private MenuTheme _theme;
    private MenuMetrics M => _theme.Metrics;

    /// <summary>
    /// Menu size (DIPs) after fitting the right column (see <see cref="FitToRightColumn"/>); 0 = not fitted yet,
    /// use the Size setting's metrics. The right column may widen up to <see cref="MaxRightWidthFactor"/> times
    /// its normal width and the menu may grow taller than the metrics height (Position clamps it to the work area).
    /// </summary>
    private double _fitWidth, _fitHeight;
    private const double MaxRightWidthFactor = 1.5;
    private double MenuW => _fitWidth > 0 ? _fitWidth : M.MenuWidth;
    private double MenuH => _fitHeight > 0 ? _fitHeight : M.MenuHeight;
    private MenuFactory _menus = null!;
    private IntPtr _hwnd;
    private bool _backdropFailed;
    private bool _allowClose;
    private bool _hiding;
    private bool _showing;      // inside ShowMenu: activation changes there are our own doing
    private long _shownTick;
    private uint _shownInput;   // GetLastInputInfo time once the menu had opened
    private int _regrabs;
    private const long ActivationGraceMs = 1000;
    private POINT? _anchorPoint;

    private View _view = View.Main;
    private View _viewBeforeSearch = View.Main;
    private Border _root = null!;
    private TranslateTransform _slide = null!;
    private Border _leftHost = null!;
    private ScrollViewer _mainScroll = null!, _allScroll = null!, _searchScroll = null!;
    private StackPanel _mainPanel = null!, _allPanel = null!, _searchPanel = null!;
    private StackPanel? _rightPanel;
    private bool _pickingFolder;
    private MenuRow _toggleRow = null!;
    private Border _toggleSeparator = null!;
    private TextBox _search = null!;
    private TextBlock _searchHint = null!;
    private MenuRow? _selected;
    private bool _allDirty = true;
    private ContextMenu? _openSubmenu;
    private MenuRow? _hoverRow;
    private Action? _hoverAction;
    private POINT _hoverLockPoint;

    /// <summary>Keyboard-navigable rows of the right column, top to bottom (items, then the power buttons).</summary>
    private readonly List<MenuRow> _rightRows = new();
    private MenuRow? _lastRightRow;
    private MenuRow? _accountRow;
    private MenuRow? _lastLeftRow;

    /// <summary>
    /// Polls the pointer while a submenu is open. An open ContextMenu captures the mouse, so the rows
    /// of this window do not reliably get MouseEnter; the poll tells which row the pointer rests on.
    /// </summary>
    private readonly DispatcherTimer _submenuWatch;
    private MenuRow? _polledRow;
    private bool _polledOverWindow;

    private readonly FileSearch _fileSearch;
    /// <summary>Files found for the search text. They arrive after the programs, and stay while they still match.</summary>
    private List<AppEntry> _files = new();
    private readonly NewPrograms _newPrograms = new();
    private IndexSnapshot? _newProgramsFor;
    /// <summary>The highlight was moved since the text was typed: results that arrive later must leave it there.</summary>
    private bool _searchMoved;

    private static string UnavailableText => L.T("This item is no longer available");

    public StartMenuWindow(AppSettings settings, AppIndex index, IconLoader icons, RecentPrograms recents,
                           StartButtonLocator locator, Action<bool> visibilityChanged, Action? contentsReleased = null)
    {
        _settings = settings;
        _index = index;
        _icons = icons;
        _recents = recents;
        _locator = locator;
        _visibilityChanged = visibilityChanged;
        _contentsReleased = contentsReleased;
        _fileSearch = new FileSearch(OnFilesFound);

        Title = L.T("Start");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        _theme = MenuTheme.Create(settings.StartMenu, WantTranslucent());
        Width = M.MenuWidth;
        Height = M.MenuHeight;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Background = Brushes.Transparent;
        FontFamily = MenuRow.TextFontFamily;
        FontSize = M.FontSize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(450) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            var a = _hoverAction;
            _hoverAction = null;
            if (IsVisible) a?.Invoke();
        };

        _submenuWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _submenuWatch.Tick += (_, _) => PollSubmenuHover();

        _trimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TrimAfter };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            TrimIdleMemory();
        };

        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) => OnDeactivated();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseMove += OnPreviewMouseMove;
        PreviewTextInput += OnPreviewTextInput;
        DpiChanged += (_, e) =>
        {
            try { SetIconScale(e.NewDpi.PixelsPerDip); }
            catch (Exception ex) { Log.Warn($"Icon DPI update failed: {ex.Message}"); }
            Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => { if (IsVisible) Position(); }));
        };
        // Contents are built on the first ShowMenu (see _built): an unused menu costs only an empty window.
    }

    // =========================================================================================
    // Public API used by the controller

    public bool IsMenuVisible => IsVisible;

    /// <summary>Creates the (empty, hidden) native window ahead of the first open. Contents are not built.</summary>
    public void PrepareHandle()
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>Opens the menu. <paramref name="clickPoint"/> selects the monitor/taskbar (null = primary).</summary>
    public void ShowMenu(POINT? clickPoint)
    {
        _anchorPoint = clickPoint;
        SuppressHoverUntilMouseMoves(); // the pointer may rest where the menu opens
        UpdateNewPrograms();
        // So that a program just added to the search path is found by its name.
        if (_settings.StartMenu.SearchRunsCommands) ThreadPool.QueueUserWorkItem(_ => ShellEnvironment.Refresh());
        _lastRightRow = null;
        _lastLeftRow = null;
        // Icons are rasterised for the monitor the menu opens on; rows built below use this scale.
        bool scaleChanged = false;
        try { scaleChanged = SetIconScale(GetMonitorScale(TargetMonitor()), refresh: false); }
        catch (Exception ex) { Log.Warn($"Reading the monitor DPI failed: {ex.Message}"); }
        _trimTimer.Stop();
        // Only a few registry reads per open; the theme, its brushes and the UI are reused unless Windows'
        // theme/accent changed (or the contents were never built).
        if (!_built || _needsRebuild || MenuTheme.CurrentSignature(_settings.StartMenu, WantTranslucent()) != _theme.Signature)
        {
            BuildUi();
            ApplyDwm();
        }
        else
        {
            ResetView();
            if (scaleChanged || _iconsReleased) RefreshIcons();
        }
        _iconsReleased = false;

        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).EnsureHandle();
        _ = SwitchKeyPressed(); // forget the click that opened the menu
        bool focused;
        _showing = true;
        try
        {
            Position();
            Show();
            Position();
            try { SetIconScale(VisualTreeHelper.GetDpi(this).PixelsPerDip); } // what WPF actually renders at
            catch (Exception ex) { Log.Warn($"Reading the window DPI failed: {ex.Message}"); }
            // No WPF Activate() first: its plain SetForegroundWindow is refused while another app has the
            // foreground, and a refused call flashes the caller, which slides an auto-hide taskbar in (and the
            // focus shuffle that follows used to close the menu again). ForceForeground uses ways that work.
            focused = ForceForeground();
            FocusSearch();
            if (_settings.StartMenu.Animations) PlayOpenAnimation();
        }
        finally
        {
            _showing = false;
        }
        _shownTick = Environment.TickCount64;
        _shownInput = LastInputTime();
        _regrabs = 0;
        _visibilityChanged(IsVisible);
        KeepFocus(focused);
    }

    /// <summary>
    /// Windows can move the focus on while the menu is opening, mostly because its Search or Start has just closed.
    /// OnDeactivated ignores that phase, so look a few times shortly after: a menu without the focus can't be typed in,
    /// and Esc doesn't close it. If the menu could not get the focus at all, as can happen right after sign-in, keep
    /// trying a little longer, unless the user goes to another window (see <see cref="MenuFocus"/>).
    /// </summary>
    /// <param name="focused">The menu got the focus when it opened.</param>
    private async void KeepFocus(bool focused)
    {
        long opened = _shownTick;
        IntPtr last = GetForegroundWindow();
        bool lastWasFlyout = IsWindowsFlyout(last);
        for (int look = 0; look < MenuFocus.LookAfterMs.Length; look++)
        {
            if (focused && look >= MenuFocus.LooksWithFocus) return;
            await Task.Delay(MenuFocus.LookAfterMs[look]);
            if (!IsVisible || _hiding || _shownTick != opened) return;
            IntPtr front = GetForegroundWindow();
            if (front == _hwnd)
            {
                if (!focused) GotFocusLate();
                continue;
            }
            if (focused)
            {
                Log.Info("Another window has the focus right after the Start menu opened; taking it back");
                focused = ForceForeground();
                if (focused) FocusSearch();
            }
            else
            {
                if (MenuFocus.UserWentElsewhere(SwitchKeyPressed(), front != last, lastWasFlyout, LastInputTime() != _shownInput))
                {
                    Log.Info("The Start menu never got the focus, and the user went to another window; leaving it there");
                    return;
                }
                if (TryForeground()) GotFocusLate();
            }
            _shownInput = LastInputTime(); // the keys pressed to get the focus are not user input
            last = GetForegroundWindow();
            lastWasFlyout = IsWindowsFlyout(last);
        }
        if (!focused) Log.Warn($"The Start menu still doesn't have the focus; in front: {DescribeForeground()}");

        void GotFocusLate()
        {
            focused = true;
            Log.Info($"The Start menu got the focus {Environment.TickCount64 - opened} ms after opening");
            FocusSearch();
        }
    }

    /// <summary>
    /// One more try, without the waiting ForceForeground does: that blocks this thread for up to a second. A flyout of
    /// Windows that is still open gets another Esc, and has until the next try to close.
    /// </summary>
    private bool TryForeground()
    {
        try
        {
            if (TakeForeground()) return true;
            if (IsWindowsFlyout(GetForegroundWindow()) && !ModifierHeld()) InputHooks.SendEscape();
        }
        catch (Exception ex) { Log.Warn($"Bringing the Start menu to the foreground failed: {ex.Message}"); }
        return false;
    }

    /// <summary>
    /// A mouse button, Tab or Enter was pressed since this was last asked. Not Alt, which EzShell presses itself, nor
    /// Win: asking resets it, and InputHooks needs it to notice a lost hook.
    /// </summary>
    private static bool SwitchKeyPressed() =>
        new[] { 0x01, 0x02, 0x04, 0x05, 0x06, 0x09, 0x0D }.Count(WentDownSinceLastAsked) > 0; // Count asks, and resets, all of them

    /// <summary>
    /// Lost activation. Normally that closes the menu; but right after opening, focus can move without the user
    /// doing anything (an auto-hide taskbar sliding in, the shell reacting to a Win key it also received, a
    /// just-closed app handing activation on). Then the menu takes the focus back (twice at most) instead of
    /// vanishing before it was seen. Any input since opening (click elsewhere, Alt+Tab, ...) closes it as usual,
    /// except typing into the search box, which many people start together with the Win key.
    /// </summary>
    private void OnDeactivated()
    {
        if (_hiding || !IsVisible || _showing) return;
        if (Environment.TickCount64 - _shownTick < ActivationGraceMs && _regrabs < 2 && (LastInputTime() == _shownInput || OnlyTyped()))
        {
            _regrabs++;
            Log.Info("Start menu lost the focus right after opening, without user input; taking it back");
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!IsVisible || _hiding) return;
                ForceForeground();
                _shownInput = LastInputTime(); // our own Alt tap (if one was needed) is not user input
                FocusSearch();
            }));
            return;
        }
        HideMenu();
    }

    /// <summary>Text was typed since opening, and no mouse button, Alt, Ctrl or Win key that could have moved the focus is down.</summary>
    private bool OnlyTyped() => _built && _search.Text.Length > 0
        && !new[] { 0x01, 0x02, 0x04, 0x05, 0x06, VK_MENU, VK_CONTROL, VK_LWIN, VK_RWIN }.Any(IsKeyDown);

    private static uint LastInputTime()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref lii) ? lii.dwTime : 0;
    }

    public void HideMenu()
    {
        if (_hiding || !IsVisible) return;
        _hiding = true;
        try
        {
            // No timer may keep running while the menu is hidden.
            CancelPendingHover();
            _submenuWatch.Stop();
            MenuRow.HoverSuppressed = false;
            if (_openSubmenu != null) { _openSubmenu.IsOpen = false; _openSubmenu = null; }
            _menus.CloseAll();
            Hide();
        }
        catch (Exception ex)
        {
            Log.Error("Hiding the Start menu failed", ex);
        }
        finally
        {
            _hiding = false;
            _visibilityChanged(false);
        }
        if (!_built) return;
        try
        {
            // Reset for next time (cheap; keeps the next open instant).
            _search.Text = "";
            ShowView(View.Main);
            // Drop what the search built right away (the rows hold icons); the rest waits for the trim timer.
            _searchPanel.Children.Clear();
        }
        catch (Exception ex) { Log.Warn($"Resetting the Start menu failed: {ex.Message}"); }
        if (_settings.General.TrimMemoryWhenIdle) _trimTimer.Start();
    }

    /// <summary>
    /// The menu has been closed for <see cref="TrimAfter"/>: release the heavy parts (All Programs tree,
    /// pinned/recent and search rows, cached icons) and give the memory back to Windows. The window and
    /// its shell (columns, right column, search box) stay, so the next open only rebuilds a few rows; the
    /// All Programs tree is rebuilt when it is next shown. Icons reload lazily.
    /// The GC + working-set trim is not done here: the app's MemoryTrimmer does it (once, off the UI thread,
    /// never while the menu is open), so the two can't run back to back.
    /// </summary>
    private void TrimIdleMemory()
    {
        try
        {
            if (IsVisible || !_settings.General.TrimMemoryWhenIdle) return;
            if (_built)
            {
                CancelPendingHover();
                _submenuWatch.Stop();
                _menus.CloseAll();
                Select(null);
                _lastLeftRow = null;
                _allPanel.Children.Clear();
                _allDirty = true;
                _searchPanel.Children.Clear();
                _files = new();
                _mainPanel.Children.Clear();
                _pinnedRows.Clear();
                _recentFilesSeq++;
                _mainDirty = true;
                // Rows that stay (right column, power, settings link) drop their bitmaps until the next open.
                foreach (var row in _rightRows)
                    if (row.Icon != null) row.Icon.Source = null;
                _iconsReleased = true;
            }
            _icons.Clear();
            Log.Info("Start menu idle: released menu contents and icons");
            try { _contentsReleased?.Invoke(); } catch (Exception ex) { Log.Warn($"Memory trim notification failed: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            Log.Warn($"Trimming Start menu memory failed: {ex.Message}");
        }
    }

    /// <summary>Settings changed: rebuild everything.</summary>
    public void ApplySettings()
    {
        if (!_settings.General.TrimMemoryWhenIdle) _trimTimer.Stop();
        if (!_built || !IsVisible)
        {
            // Hidden: only the window itself follows the settings now; the contents are (re)built on the
            // next open, so a series of changes in the settings window costs nothing here.
            _needsRebuild = _built;
            _backdropFailed = false;
            _theme = MenuTheme.Create(_settings.StartMenu, WantTranslucent());
            Width = M.MenuWidth;
            Height = M.MenuHeight;
            FontSize = M.FontSize;
            ApplyDwm();
            return;
        }
        var view = _view == View.Search ? _viewBeforeSearch : _view;
        bool visible = IsVisible;

        // Pinning/unpinning from the open menu saves the settings, which lands here and rebuilds the
        // whole UI. Remember where the user was so the rebuild does not collapse every All Programs
        // folder, jump back to the top and throw away the search text.
        string searchText = "";
        HashSet<string>? expanded = null;
        double allOffset = 0, mainOffset = 0;
        if (visible)
        {
            try
            {
                searchText = _search.Text;
                allOffset = _allScroll.VerticalOffset;
                mainOffset = _mainScroll.VerticalOffset;
                expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectExpandedFolders(_allPanel, "", expanded);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not capture Start menu state: {ex.Message}");
            }
        }

        _backdropFailed = false;
        BuildUi();
        ApplyDwm();
        if (!visible) return;

        try
        {
            if (view == View.AllPrograms && _settings.StartMenu.ShowAllPrograms)
            {
                ShowView(View.AllPrograms);
                if (expanded is { Count: > 0 }) RestoreExpandedFolders(_allPanel, "", expanded);
            }
            if (searchText.Length > 0)
            {
                _search.Text = searchText; // switches to the search view, remembering the view underneath
                _search.CaretIndex = searchText.Length;
            }
            var scroll = view == View.AllPrograms ? _allScroll : _mainScroll;
            double offset = view == View.AllPrograms ? allOffset : mainOffset;
            if (offset > 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try { scroll.UpdateLayout(); scroll.ScrollToVerticalOffset(offset); }
                    catch { }
                }));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not restore Start menu state: {ex.Message}");
        }
        FocusSearch();
    }

    private static string FolderKey(string prefix, FolderState st) => prefix + "/" + st.Node.Name;

    private static void CollectExpandedFolders(Panel panel, string prefix, HashSet<string> into)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is MenuRow { Payload: FolderState st } && st.Expanded)
            {
                string key = FolderKey(prefix, st);
                into.Add(key);
                CollectExpandedFolders(st.Panel, key, into);
            }
        }
    }

    private void RestoreExpandedFolders(Panel panel, string prefix, HashSet<string> keys)
    {
        foreach (UIElement child in panel.Children.Cast<UIElement>().ToList())
        {
            if (child is MenuRow { Payload: FolderState st } row)
            {
                string key = FolderKey(prefix, st);
                if (!keys.Contains(key)) continue;
                ToggleFolder(row, st, true, bringIntoView: false);
                RestoreExpandedFolders(st.Panel, key, keys);
            }
        }
    }

    public void OnIndexUpdated()
    {
        _allDirty = true;
        _mainDirty = true;
        UpdateNewPrograms();
        // Hidden (or never built): rebuild lazily on the next open instead of now.
        if (!_built || !IsVisible) return;
        if (_view == View.Search) UpdateSearchResults(sameText: true);
        else if (_view == View.Main) RefreshMainView();
        else if (_view == View.AllPrograms && !_allPanel.Children.OfType<MenuRow>().Any())
        {
            // All Programs was opened while still indexing and shows only "Loading programs...":
            // fill it now instead of leaving the placeholder until the user switches views.
            BuildAllPrograms();
        }
    }

    /// <summary>Hides the menu when a click lands outside every window of this thread.</summary>
    public void OnOutsideClick(POINT pt)
    {
        if (!IsVisible) return;
        foreach (PresentationSource src in PresentationSource.CurrentSources)
        {
            if (src is HwndSource hs && hs.Dispatcher == Dispatcher && hs.Handle != IntPtr.Zero
                && IsWindowVisible(hs.Handle) && GetWindowRect(hs.Handle, out var r) && r.Contains(pt))
                return;
        }
        HideMenu();
    }

    public void CloseForGood()
    {
        _allowClose = true;
        try { Close(); } catch { }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideMenu();
        }
        base.OnClosing(e);
    }

    // =========================================================================================
    // Window chrome, DWM, positioning, activation

    private bool WantTranslucent() =>
        _settings.StartMenu.UseTranslucency && !_backdropFailed
        && Environment.OSVersion.Version.Build >= 17763
        && MenuTheme.AllowsTranslucency(_settings.StartMenu)
        && MenuTheme.ReadTransparencyEnabled();

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        try
        {
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        }
        catch (Exception ex) { Log.Error("AddHook failed", ex); }
        ApplyDwm();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Alt taps (ours or the user's) must not put the window into system-menu mode.
        if (msg == WM_SYSCOMMAND && ((long)wParam & 0xFFF0) == SC_KEYMENU)
            handled = true;
        // Windows' theme changed while the menu is open (a contrast theme has a keyboard shortcut). When it is
        // closed the next open notices by itself.
        if (msg is WM_SYSCOLORCHANGE or WM_THEMECHANGED or WM_SETTINGCHANGE && IsVisible)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (IsVisible && MenuTheme.CurrentSignature(_settings.StartMenu, WantTranslucent()) != _theme.Signature) ApplySettings();
            }));
        return IntPtr.Zero;
    }

    private void ApplyDwm()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            int dark = _theme.IsDark ? 1 : 0;
            DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int corner = _theme.SquareCorners ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
            DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            // Animations off: also no DWM show/hide fade, so the menu closes instantly.
            int noTransitions = _settings.StartMenu.Animations ? 0 : 1;
            DwmSetWindowAttribute(_hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref noTransitions, sizeof(int));

            if (_theme.Translucent)
            {
                var src = HwndSource.FromHwnd(_hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                int hr1 = DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                // DWMWA_SYSTEMBACKDROP_TYPE (acrylic "transient window") is accepted for this borderless
                // popup but never drawn, so the menu looked solid. The accent-policy blur does render on
                // popups; keep the system backdrop off so the two never stack.
                int none = DWMSBT_NONE;
                DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
                bool blurred = Backdrop.EnableAcrylic(_hwnd, _theme.IsDark);
                if (hr1 != 0 || !blurred)
                {
                    Log.Warn($"Acrylic backdrop unavailable (0x{hr1:X8}, accent {blurred}); using a solid background");
                    _backdropFailed = true;
                    if (_built) BuildUi();
                    else _theme = MenuTheme.Create(_settings.StartMenu, WantTranslucent());
                    ApplyDwm();
                }
            }
            else
            {
                int none = DWMSBT_NONE;
                DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
                Backdrop.Disable(_hwnd);
                // Undo what a translucent theme set up earlier (Windows transparency switched off while
                // running), else the extended glass frame and transparent surface stay in place.
                var margins = new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
                DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                var src = HwndSource.FromHwnd(_hwnd);
                if (src?.CompositionTarget != null && _theme.RightBackground is SolidColorBrush bg)
                    src.CompositionTarget.BackgroundColor = bg.Color;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Applying DWM attributes failed", ex);
        }
    }

    /// <summary>Places the window at the Start button (see <see cref="MenuPlacement"/>), in physical pixels.</summary>
    private void Position()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var tb = _locator.FindFor(_anchorPoint);
            IntPtr mon = TargetMonitor(tb);
            if (!TryGetMonitorInfo(mon, out var mi)) return;
            double scale = GetMonitorScale(mon);

            // The locator falls back to the primary taskbar when the clicked monitor has none: its
            // Start button and edge say nothing about this monitor, so do not place relative to it.
            if (tb is TaskbarInfo other && StartButtonLocator.MonitorOf(other) != mon) tb = null;

            RECT? bar = null;
            if (tb is TaskbarInfo info && GetWindowRect(info.Hwnd, out var br)) bar = br;
            var (x, y, w, h) = MenuPlacement.Place(mi.rcWork, mi.rcMonitor, bar, tb?.StartRect,
                                                   (int)Math.Round(MenuW * scale), (int)Math.Round(MenuH * scale));
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            Log.Error("Positioning the Start menu failed", ex);
        }
    }

    /// <summary>The monitor the menu opens on (the clicked taskbar's, else the primary taskbar's).</summary>
    private IntPtr TargetMonitor() => TargetMonitor(_locator.FindFor(_anchorPoint));

    private IntPtr TargetMonitor(TaskbarInfo? tb)
    {
        if (_anchorPoint is POINT p) return MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
        if (tb is TaskbarInfo t) return StartButtonLocator.MonitorOf(t);
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        return tray != IntPtr.Zero ? MonitorFromWindow(tray, MONITOR_DEFAULTTOPRIMARY)
                                   : MonitorFromPoint(new POINT(0, 0), MONITOR_DEFAULTTOPRIMARY);
    }

    /// <summary>
    /// Sets the scale icons are rasterised at. Returns true if it changed; then (unless
    /// <paramref name="refresh"/> is false) reloads the icons of the existing rows at the new size.
    /// </summary>
    private bool SetIconScale(double scale, bool refresh = true)
    {
        if (!double.IsFinite(scale) || scale <= 0) return false;
        double old = _icons.Scale;
        _icons.Scale = scale;
        if (Math.Abs(_icons.Scale - old) < 0.01) return false;
        // Existing rows are reloaded by RefreshIcons; rows built later use the new scale.
        if (refresh) RefreshIcons();
        return true;
    }

    /// <summary>Re-requests the icon of every row in the left column at the current scale.</summary>
    private void RefreshIcons()
    {
        try
        {
            foreach (var panel in new Panel?[] { _mainPanel, _allPanel, _searchPanel, _rightPanel })
                if (panel != null) RefreshIcons(panel);
            // Rows outside those panels (EzShell settings link at the bottom of the right column).
            foreach (var row in _rightRows)
                if (row is { Icon: { } img, IconPath: { } path } && row.IconLogicalSize > 0 && img.Source == null)
                    _icons.Request(img, path, row.IconLogicalSize);
        }
        catch (Exception ex)
        {
            Log.Warn($"Refreshing Start menu icons failed: {ex.Message}");
        }
    }

    private void RefreshIcons(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is MenuRow { Icon: { } img, IconPath: { } path } row && row.IconLogicalSize > 0)
                _icons.Request(img, path, row.IconLogicalSize);
            else if (child is Panel p) RefreshIcons(p);
        }
    }

    /// <summary>Loads a row's icon and remembers where it came from (for DPI changes).</summary>
    private void RequestIcon(MenuRow row, string? path, int size)
    {
        if (row.Icon == null || string.IsNullOrWhiteSpace(path)) return;
        row.IconPath = path;
        row.IconLogicalSize = size;
        _icons.Request(row.Icon, path, size);
    }

    /// <summary>Makes the menu the foreground window so it receives typing.</summary>
    private bool ForceForeground()
    {
        if (_hwnd == IntPtr.Zero) return false;
        try
        {
            if (TakeForeground()) return true;
            // Windows needs a moment after one of its own menus closed before it lets another window in front.
            if (CloseWindowsFlyout())
                for (int i = 0; i < 8; i++)
                {
                    if (TakeForeground()) return true;
                    Thread.Sleep(50);
                }
            Log.Warn($"Could not bring the Start menu to the foreground; in front: {DescribeForeground()}");
        }
        catch (Exception ex)
        {
            Log.Error("ForceForeground failed", ex);
        }
        return false;
    }

    /// <summary>The kind of window in front, for the log. Never its title, which can hold private text.</summary>
    private static string DescribeForeground() =>
        GetForegroundWindow() is var fg && fg == IntPtr.Zero ? "no window" : GetClassName(fg);

    private bool TakeForeground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == _hwnd) return true;

        // Sharing the foreground thread's input state first: a plain SetForegroundWindow from the background is refused
        // and flashes (which reveals an auto-hide taskbar). Not with an app that doesn't respond: sharing its input
        // state would freeze this thread, and with it the menu, for as long as the app hangs.
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        uint me = GetCurrentThreadId();
        if (fgThread != 0 && fgThread != me && IsResponding(fg))
        {
            bool attached = AttachThreadInput(me, fgThread, true);
            try
            {
                BringWindowToTop(_hwnd);
                SetForegroundWindow(_hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(me, fgThread, false);
            }
        }
        if (GetForegroundWindow() == _hwnd) return true;
        if (SetForegroundWindow(_hwnd) && GetForegroundWindow() == _hwnd) return true;

        InputHooks.WithAltTap(() => SetForegroundWindow(_hwnd));
        return GetForegroundWindow() == _hwnd;
    }

    /// <summary>
    /// Windows' Search and its own Start menu keep the focus: while one of them is open, no program can take it, and what
    /// is typed goes there. Both close with Esc, Search perhaps only at the second one when it holds text. Waits about
    /// a second at most. True if one was open and is closed.
    /// </summary>
    private static bool CloseWindowsFlyout()
    {
        static bool IsOpen() => IsWindowsFlyout(GetForegroundWindow());
        if (!IsOpen()) return false;
        for (int i = 0; i < 25 && ModifierHeld(); i++) Thread.Sleep(15);
        if (ModifierHeld()) return false;
        for (int press = 0; press < 2; press++)
        {
            InputHooks.SendEscape();
            for (int i = 0; i < 25; i++)
            {
                if (!IsOpen()) return true;
                Thread.Sleep(15);
            }
        }
        return false;
    }

    /// <summary>Windows' Search or its own Start menu.</summary>
    private static bool IsWindowsFlyout(IntPtr hwnd) => hwnd != IntPtr.Zero && GetClassName(hwnd) == "Windows.UI.Core.CoreWindow";

    /// <summary>Esc with one of these held, say from opening the menu with Ctrl+Esc, would be another shortcut.</summary>
    private static bool ModifierHeld() =>
        IsKeyDown(VK_CONTROL) || IsKeyDown(VK_SHIFT) || IsKeyDown(VK_MENU) || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);

    /// <summary>Whether a window handles messages right now. Waits a tenth of a second at most.</summary>
    private static bool IsResponding(IntPtr hwnd) =>
        !IsHungAppWindow(hwnd)
        && SendMessageTimeout(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_BLOCK | SMTO_ABORTIFHUNG, 100, out _) != IntPtr.Zero;

    private void FocusSearch()
    {
        _search.Focus();
        Keyboard.Focus(_search);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible) { _search.Focus(); Keyboard.Focus(_search); }
        }));
    }

    private void PlayOpenAnimation()
    {
        if (!SystemParameters.ClientAreaAnimation) return; // "Animation effects" is off in Windows
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
    }

    // =========================================================================================
    // Building the UI

    private void BuildUi()
    {
        _built = true;
        _needsRebuild = false;
        CountNewPrograms(); // the setting may have changed
        _theme = MenuTheme.Create(_settings.StartMenu, WantTranslucent());
        Width = M.MenuWidth;
        Height = M.MenuHeight;
        FontSize = M.FontSize;
        _menus?.CloseAll();
        _menus = new MenuFactory(_theme, _icons, path => HideAndOpen(() => Launcher.Launch(path), path))
        {
            AddFolderToStartMenu = AddCustomFolder,
        };

        Resources.MergedDictionaries.Clear();
        if (MenuFactory.Styles != null) Resources.MergedDictionaries.Add(MenuFactory.Styles);
        _menus.ApplyBrushes(Resources);

        _selected = null;
        _openSubmenu = null;
        _submenuWatch.Stop();
        CancelPendingHover();
        _iconsReleased = false;
        _rightRows.Clear();
        _accountRow = null;
        _lastRightRow = null;
        _lastLeftRow = null;

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(M.LeftWidth) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = BuildLeftColumn();
        layout.Children.Add(left);

        var right = BuildRightColumn();
        Grid.SetColumn(right, 1);
        layout.Children.Add(right);
        _rightColumn = right;

        _slide = new TranslateTransform();
        _root = new Border
        {
            Child = layout,
            BorderBrush = _theme.MenuBorder,
            BorderThickness = new Thickness(0),
            RenderTransform = _slide,
        };
        Content = _root;
        FitToRightColumn();
        // Without the acrylic backdrop a transparent window background renders black, which showed
        // through while the open animation fades the content in.
        Background = _theme.Translucent ? Brushes.Transparent : _theme.RightBackground;

        _allDirty = true;
        RebuildMainView();
        ShowView(View.Main);
        ApplyDwmIfReady();
    }

    private UIElement? _rightColumn;

    /// <summary>
    /// Sizes the menu so the right column shows all its items: the column widens (up to
    /// <see cref="MaxRightWidthFactor"/>x) for long names, which wrap to two lines beyond that, and the menu grows
    /// taller than the Size setting's height when the items need it. Position() keeps it inside the work area;
    /// only then does the column scroll. Must run after the column is in the window (inherited font settings).
    /// </summary>
    private void FitToRightColumn()
    {
        double oldW = _fitWidth, oldH = _fitHeight;
        _fitWidth = _fitHeight = 0;
        if (_rightColumn is not { } right) return;
        try
        {
            double baseRight = M.MenuWidth - M.LeftWidth;
            double maxRight = Math.Round(baseRight * MaxRightWidthFactor);
            // Natural width: every label on one line.
            right.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double rightW = Math.Clamp(Math.Ceiling(right.DesiredSize.Width), baseRight, maxRight);
            // Height at that width (labels still too long now wrap to two lines).
            right.Measure(new Size(rightW, double.PositiveInfinity));
            double needH = Math.Ceiling(right.DesiredSize.Height);
            _fitWidth = M.LeftWidth + rightW;
            _fitHeight = Math.Max(M.MenuHeight, needH);
            right.InvalidateMeasure();
        }
        catch (Exception ex)
        {
            Log.Warn($"Fitting the Start menu to the right column failed: {ex.Message}");
            _fitWidth = _fitHeight = 0;
        }
        Width = MenuW;
        Height = MenuH;
        // Rebuilt while open (e.g. a folder was added from the menu): move/resize now, not on the next open.
        if (IsVisible && (oldW != _fitWidth || oldH != _fitHeight)) Position();
    }

    private void ApplyDwmIfReady()
    {
        // Dark-mode attribute must follow the theme; backdrop is handled by ApplyDwm callers.
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            int dark = _theme.IsDark ? 1 : 0;
            DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch { }
    }

    private int LargeIcon => _settings.StartMenu.LargeIcons ? M.BigIcon : M.SmallIcon;
    private int SearchIcon => _settings.StartMenu.LargeIcons ? M.SearchBigIcon : M.SearchSmallIcon;
    private int SmallIcon => M.SmallIcon;

    private ScrollViewer MakeScroll(StackPanel content)
    {
        var sv = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            CanContentScroll = false,
            PanningMode = PanningMode.VerticalOnly,
            Padding = new Thickness(0, 6, 0, 6),
        };
        if (MenuFactory.Styles?["SR.ScrollBar"] is Style sb) sv.Resources[typeof(ScrollBar)] = sb;
        WheelScroll.Attach(sv);
        return sv;
    }

    private UIElement BuildLeftColumn()
    {
        var grid = new Grid { Background = _theme.LeftBackground, AllowDrop = true };
        grid.DragOver += OnPinDragOver;
        grid.DragLeave += (_, _) => RemoveDropMarker();
        grid.Drop += OnPinDrop;
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _mainPanel = new StackPanel();
        _allPanel = new StackPanel();
        _searchPanel = new StackPanel();
        _mainScroll = MakeScroll(_mainPanel);
        _allScroll = MakeScroll(_allPanel);
        _searchScroll = MakeScroll(_searchPanel);

        _leftHost = new Border { Child = _mainScroll };
        grid.Children.Add(_leftHost);

        _toggleSeparator = MakeSeparator();
        Grid.SetRow(_toggleSeparator, 1);
        grid.Children.Add(_toggleSeparator);

        _toggleRow = new MenuRow(_theme, HoverSelect, L.T("All Programs"), 0, MenuRow.ChevronRight, bold: true,
                                 padding: new Thickness(12, 8, 10, 8));
        if (!_settings.StartMenu.ShowAllPrograms)
        {
            _toggleRow.Visibility = Visibility.Collapsed;
            _toggleSeparator.Visibility = Visibility.Collapsed;
        }
        _toggleRow.Invoked = () => SwitchView(_view == View.AllPrograms ? View.Main : View.AllPrograms);
        Grid.SetRow(_toggleRow, 2);
        grid.Children.Add(_toggleRow);

        grid.Children.Add(BuildSearchBox());
        return grid;
    }

    private UIElement BuildSearchBox()
    {
        var host = new Grid();
        _searchHost = host;
        Grid.SetRow(host, 3);

        // The box's frame is a separate Border and the TextBox sits inside it with a plain margin, no
        // Padding: the template used to apply Padding as the content host's Margin while the TextBox also
        // honours Padding itself, so the 30px indent was applied twice and the caret (and typed text)
        // started in the middle of the "Search programs" hint. Now caret, typed text and hint share x=32.
        host.Children.Add(new Border
        {
            Background = _theme.SearchBackground,
            BorderBrush = _theme.SearchBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
        });

        _search = new TextBox
        {
            Background = Brushes.Transparent,
            Foreground = _theme.Foreground,
            CaretBrush = _theme.Foreground,
            SelectionBrush = _theme.AccentBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(30, 1, 8, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = M.FontSize,
        };
        if (MenuFactory.Styles?["SR.SearchBox"] is Style st) _search.Style = st;
        _search.TextChanged += (_, _) => OnSearchChanged();
        // The Apps key / Shift+F10 open the selected row's menu (OnPreviewKeyDown); keep the search box's
        // own Cut/Copy/Paste menu from popping up on top of it. CursorLeft/Top are -1 for keyboard requests.
        _search.ContextMenuOpening += (_, e) =>
        {
            if (_selected != null && e.CursorLeft < 0 && e.CursorTop < 0) e.Handled = true;
        };
        host.Children.Add(_search);

        var glyph = new TextBlock
        {
            Text = "",
            FontFamily = MenuRow.GlyphFontFamily,
            FontSize = M.FontSize,
            Foreground = _theme.SecondaryForeground,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            IsHitTestVisible = false,
        };
        host.Children.Add(glyph);

        _searchHint = new TextBlock
        {
            Text = SearchHint(_settings.StartMenu),
            Foreground = _theme.SecondaryForeground,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32, 0, 0, 0),
            IsHitTestVisible = false,
        };
        host.Children.Add(_searchHint);
        AutomationProperties.SetName(_search, _searchHint.Text);
        UpdateSearchHost();
        return host;
    }

    /// <summary>The gray text in the empty search box.</summary>
    public static string SearchHint(StartMenuSettings s) =>
        s.SearchIncludesFiles ? L.T("Search programs and files") : s.SearchIncludesSettings ? L.T("Search programs and settings") : L.T("Search programs");

    /// <summary>
    /// With ShowSearchBox off the box is still there, zero-height and invisible, so it keeps keyboard focus:
    /// typing after Win still searches, and the box appears while it has text.
    /// </summary>
    private void UpdateSearchHost()
    {
        if (_searchHost == null) return;
        bool show = _settings.StartMenu.ShowSearchBox || (_search != null && _search.Text.Length > 0);
        _searchHost.Height = show ? M.ControlHeight : 0;
        _searchHost.Margin = show ? new Thickness(10, 6, 10, 10) : new Thickness(10, 0, 10, 4);
        _searchHost.Opacity = show ? 1 : 0;
        _searchHost.IsHitTestVisible = show;
    }

    private UIElement BuildRightColumn()
    {
        var grid = new Grid { Background = _theme.RightBackground };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var s = _settings.StartMenu;
        if (s.ShowUserHeader) grid.Children.Add(BuildUserHeader());

        var items = new StackPanel { Margin = new Thickness(0, s.ShowUserHeader ? 2 : 10, 0, 0) };
        int lastGroup = -1;
        foreach (var def in RightColumnItems.All)
        {
            var mode = RightColumnItems.ModeFor(s, def.Id);
            if (mode == RightItemMode.Hidden) continue;
            // A folder item whose folder does not exist (e.g. no Music folder) would be a dead entry
            // that closes the menu and does nothing: leave it out. One on a server or drive that is not there
            // right now stays: this column is built once, so it would not come back when the folder does.
            if (def.Folder != null && !FolderAvailable(def)) continue;
            if (lastGroup >= 0 && def.Group != lastGroup) items.Children.Add(MakeSeparator(_theme.Right));
            lastGroup = def.Group;
            items.Children.Add(BuildRightRow(def, mode == RightItemMode.Menu && def.SupportsMenu));
        }
        AddCustomFolderRows(items, s);
        _rightPanel = items;
        var scroll = MakeScroll(items);
        scroll.Padding = new Thickness(0);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        // Bottom: "EzShell settings" link, then the power button (each can be switched off).
        var bottom = new StackPanel();
        if (s.ShowEzShellSettingsLink)
        {
            bottom.Children.Add(MakeSeparator(_theme.Right));
            bottom.Children.Add(BuildSettingsLink());
        }
        if (s.ShowPowerButton) bottom.Children.Add(BuildPowerButton());
        else if (bottom.Children.Count > 0) bottom.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(bottom, 2);
        grid.Children.Add(bottom);

        // Right-click on the empty part of the column (rows handle their own right clicks).
        grid.MouseRightButtonUp += (_, e) =>
        {
            try
            {
                if (e.Handled) return;
                e.Handled = true;
                var m = _menus.Create();
                m.Items.Add(_menus.Item(L.T("Add folder to Start menu..."), PickFolderToAdd));
                m.PlacementTarget = grid;
                m.Placement = PlacementMode.MousePoint;
                m.IsOpen = true;
            }
            catch (Exception ex) { Log.Error("Opening the right column menu failed", ex); }
        };
        return grid;
    }

    // ---- Custom folders (right column) -----------------------------------------------------

    /// <summary>Adds the user's folders (Mode Link/Menu) below the built-in items, after a separator.</summary>
    private void AddCustomFolderRows(StackPanel items, StartMenuSettings s)
    {
        bool separated = false;
        foreach (var cf in s.CustomFolders ?? new List<CustomFolder>())
        {
            try
            {
                if (cf == null || cf.Mode == RightItemMode.Hidden || string.IsNullOrWhiteSpace(cf.Path)) continue;
                string path = ExpandFolderPath(cf.Path);
                if (PathCheck.IsMissing(path)) continue; // like the built-in folder items: no dead entries
                string label = !string.IsNullOrWhiteSpace(cf.Name) ? cf.Name!.Trim() : FolderDisplayName(path);
                var def = new RightItemDef("Custom:" + path, label, int.MaxValue,
                                           () => Launcher.OpenFolder(path), () => path, iconPath: path);
                if (!separated && items.Children.Count > 0) items.Children.Add(MakeSeparator(_theme.Right));
                separated = true;
                var entry = cf;
                items.Children.Add(BuildRightRow(def, cf.Mode == RightItemMode.Menu,
                                                 contextMenu: () => BuildCustomFolderContextMenu(entry, def)));
            }
            catch (Exception ex)
            {
                Log.Warn($"Custom Start menu folder '{cf?.Path}' could not be shown: {ex.Message}");
            }
        }
    }

    private ContextMenu BuildCustomFolderContextMenu(CustomFolder cf, RightItemDef def)
    {
        var m = _menus.Create();
        m.Items.Add(_menus.Item(L.T("Open"), () => HideAndOpen(def.Open), bold: true));
        m.Items.Add(new Separator());
        m.Items.Add(cf.Mode == RightItemMode.Menu
            ? _menus.Item(L.T("Show as link"), () => SetCustomFolderMode(cf.Path, RightItemMode.Link))
            : _menus.Item(L.T("Show as menu"), () => SetCustomFolderMode(cf.Path, RightItemMode.Menu)));
        m.Items.Add(_menus.Item(L.T("Remove from Start menu"), () => RemoveCustomFolder(cf.Path)));
        m.Items.Add(new Separator());
        m.Items.Add(_menus.Item(L.T("Add folder to Start menu..."), PickFolderToAdd));
        return m;
    }

    private static string ExpandFolderPath(string path)
    {
        try { return Environment.ExpandEnvironmentVariables(path.Trim()); }
        catch { return path.Trim(); }
    }

    /// <summary>Same identity as AppSettings.Normalize uses to drop duplicates.</summary>
    private static string CustomFolderKey(string path) => path.Trim().TrimEnd('\\');

    private static bool SameFolder(string? a, string? b) =>
        a != null && b != null && string.Equals(CustomFolderKey(a), CustomFolderKey(b), StringComparison.OrdinalIgnoreCase);

    private static string FolderDisplayName(string path)
    {
        // SHGetFileInfo honours desktop.ini names ("Local Disk (C:)", localized folders) but touches the disk.
        string? name = PathCheck.MayBlock(path) ? null : GetShellDisplayName(path);
        if (!string.IsNullOrWhiteSpace(name)) return name!;
        string trimmed = path.TrimEnd('\\');
        string leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? path : leaf;
    }

    /// <summary>Adds a folder to the right column (Menu mode), or shows it again if it was hidden.</summary>
    private void AddCustomFolder(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            var list = _settings.StartMenu.CustomFolders ??= new List<CustomFolder>();
            var existing = list.FirstOrDefault(f => f != null && SameFolder(f.Path, dir));
            if (existing != null)
            {
                if (existing.Mode != RightItemMode.Hidden) return; // already shown
                existing.Mode = RightItemMode.Menu;
            }
            else
            {
                list.Add(new CustomFolder { Path = dir, Mode = RightItemMode.Menu });
            }
            _settings.Save(); // raises Saved -> controller -> ApplySettings (rebuilds the right column)
        }
        catch (Exception ex)
        {
            Log.Error($"Adding '{dir}' to the Start menu failed", ex);
        }
    }

    private void RemoveCustomFolder(string path)
    {
        try
        {
            var list = _settings.StartMenu.CustomFolders;
            if (list == null || list.RemoveAll(f => f != null && SameFolder(f.Path, path)) == 0) return;
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error($"Removing '{path}' from the Start menu failed", ex);
        }
    }

    private void SetCustomFolderMode(string path, RightItemMode mode)
    {
        try
        {
            bool changed = false;
            foreach (var f in _settings.StartMenu.CustomFolders ?? new List<CustomFolder>())
            {
                if (f == null || !SameFolder(f.Path, path) || f.Mode == mode) continue;
                f.Mode = mode;
                changed = true;
            }
            if (changed) _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error($"Changing how '{path}' is shown failed", ex);
        }
    }

    /// <summary>
    /// Asks for a folder and adds it. The menu is hidden first: it is topmost, closes when it loses
    /// activation, and would otherwise sit on top of the dialog or fight it for the foreground.
    /// </summary>
    private void PickFolderToAdd()
    {
        if (_pickingFolder) return;
        HideMenu();
        // Let the context menu that invoked this finish closing before a modal loop starts. Our process
        // just received the click, so the dialog is still allowed to take the foreground.
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (_pickingFolder) return;
            _pickingFolder = true;
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = L.T("Add folder to Start menu"),
                    Multiselect = false,
                };
                try
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home)) dlg.InitialDirectory = home;
                }
                catch { }
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                    AddCustomFolder(dlg.FolderName);
            }
            catch (Exception ex)
            {
                Log.Error("The folder picker failed", ex);
            }
            finally
            {
                _pickingFolder = false;
            }
        }));
    }

    /// <summary>"EzShell settings" row: opens this app's settings window.</summary>
    private MenuRow BuildSettingsLink()
    {
        var row = new MenuRow(_theme.Right, HoverSelect, L.T("EzShell settings"), SmallIcon, padding: new Thickness(10, 5, 8, 5));
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) RequestIcon(row, exe, SmallIcon);
        }
        catch { }
        row.Invoked = OpenEzShellSettings;
        row.ContextMenuFactory = () =>
        {
            var m = _menus.Create();
            m.Items.Add(_menus.Item(L.T("Open"), OpenEzShellSettings, bold: true));
            return m;
        };
        _rightRows.Add(row);
        return row;
    }

    private void OpenEzShellSettings()
    {
        // Open the settings window first (our process still owns the foreground, so it may activate),
        // then close the menu; the menu would also close itself when the settings window activates.
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            try
            {
                if (Application.Current is global::EzShell.App app) app.ShowSettings();
                else Log.Warn("EzShell settings: no application object");
            }
            catch (Exception ex) { Log.Error("Opening EzShell settings from the Start menu failed", ex); }
            finally
            {
                try { HideMenu(); } catch { }
            }
        }));
    }

    private UIElement BuildUserHeader()
    {
        double picSize = M.AccountPicture;
        // DockPanel: the name gets the column's remaining width (and is trimmed only past it).
        var panel = new DockPanel { LastChildFill = true, Margin = new Thickness(14, M.V(16), 10, M.V(10)) };
        var pic = new Border
        {
            Width = picSize,
            Height = picSize,
            CornerRadius = new CornerRadius(picSize / 2),
            Background = _theme.Right.PowerBackground,
        };
        try
        {
            var path = UserInfo.AccountPicturePath();
            if (path != null)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                // As many pixels as the picture takes on this screen: 96 were too few from 200% scaling on.
                bmp.DecodePixelWidth = UserInfo.AccountPicturePixels(picSize, _icons.Scale);
                bmp.EndInit();
                bmp.Freeze();
                pic.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Account picture failed to load: {ex.Message}");
        }
        // A row like the others, so the arrow keys and screen readers reach it; its highlight is a ring around the
        // picture. The margin takes back the ring's width: the picture stays where it is.
        const double ring = 3;
        var row = new MenuRow(_theme.Right, HoverSelect, L.T("Account settings"), 0)
        {
            Child = pic,
            Padding = new Thickness(ring - MenuRow.OutlineWidth),
            Margin = new Thickness(-ring),
            CornerRadius = new CornerRadius(picSize / 2 + ring),
            Cursor = Cursors.Hand,
            ToolTip = MenuRow.MakeToolTip(_theme, L.T("Account settings")),
        };
        void OpenAccount() => HideAndOpen(() => Launcher.Launch("ms-settings:yourinfo"));
        row.Invoked = OpenAccount;
        row.ContextMenuFactory = () =>
        {
            var m = _menus.Create();
            m.Items.Add(_menus.Item(L.T("Account settings"), OpenAccount, bold: true));
            return m;
        };
        _accountRow = row;
        _rightRows.Add(row);
        DockPanel.SetDock(row, Dock.Left);
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock
        {
            Text = UserInfo.DisplayNameOrUser,
            FontSize = M.Font(15),
            FontWeight = FontWeights.SemiBold,
            Foreground = _theme.Right.Foreground,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0),
        });
        return panel;
    }

    private static bool FolderAvailable(RightItemDef def)
    {
        try { return def.Folder!.Invoke() is { Length: > 0 } path && !PathCheck.IsMissing(path); }
        catch { return true; }
    }

    private MenuRow BuildRightRow(RightItemDef def, bool asMenu, Func<ContextMenu>? contextMenu = null)
    {
        string label = def.Id == "UserFolder" ? L.T("Personal folder") : def.Label;
        int iconSize = def.IconPath != null ? SmallIcon : 0;
        var row = new MenuRow(_theme.Right, HoverSelect, label, iconSize, asMenu ? MenuRow.ChevronRight : null,
                              padding: new Thickness(10, iconSize > 0 ? 5 : 7, 8, iconSize > 0 ? 5 : 7));
        row.AllowTwoLines(); // long folder names wrap once the column is at its widest (FitToRightColumn)
        if (iconSize > 0) RequestIcon(row, def.IconPath, iconSize);
        _rightRows.Add(row);
        if (asMenu)
        {
            row.Invoked = () => OpenFolderMenu(row, def);
            row.OpenSubmenuFromKeyboard = () => OpenFolderMenu(row, def, focusFirst: true);
            if (_settings.StartMenu.OpenSubmenusOnHover)
            {
                row.Hovered = () => StartHover(row, () => OpenFolderMenu(row, def));
                row.HoverEnded = () => CancelHover(row);
            }
        }
        else
        {
            row.Invoked = () => HideAndOpen(def.Open);
        }
        row.ContextMenuFactory = contextMenu ?? (() =>
        {
            var m = _menus.Create();
            m.Items.Add(_menus.Item(L.T("Open"), () => HideAndOpen(def.Open), bold: true));
            return m;
        });
        return row;
    }

    private UIElement BuildPowerButton()
    {
        var item = PowerActions.ReadSupport().ButtonItem(PowerActions.From(_settings.StartMenu.PowerButtonAction));
        var border = new Border
        {
            Background = _theme.Right.PowerBackground,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(10, 6, 10, 10),
            Height = M.ControlHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var main = new MenuRow(_theme.Right, HoverSelect, PowerActions.Label(item), 0, padding: new Thickness(10, 0, 8, 0))
        {
            Margin = new Thickness(0),
            ToolTip = MenuRow.MakeToolTip(_theme, PowerActions.Label(item)),
        };
        main.Label.HorizontalAlignment = HorizontalAlignment.Center;
        main.Invoked = () => { HideMenu(); PowerActions.Run(item); };
        grid.Children.Add(main);
        _rightRows.Add(main);

        var arrow = new MenuRow(_theme.Right, HoverSelect, "", 0, MenuRow.ChevronRight, padding: new Thickness(2, 0, 10, 0))
        {
            Margin = new Thickness(0),
            Width = 30,
            ToolTip = MenuRow.MakeToolTip(_theme, L.T("More power options")),
        };
        void OpenPowerMenu(bool focusFirst)
        {
            try
            {
                _hoverTimer.Stop();
                if (_openSubmenu is { IsOpen: true } open && open.PlacementTarget == arrow)
                {
                    if (focusFirst) FocusFirstItem(open);
                    return;
                }
                var m = _menus.Create();
                var support = PowerActions.ReadSupport();
                foreach (var p in PowerActions.MenuOrder)
                {
                    var pi = p;
                    if (!support.Offers(pi)) continue;
                    m.Items.Add(_menus.Item(PowerActions.Label(pi), () => { HideMenu(); PowerActions.Run(pi); }, bold: pi == item));
                    if (pi == PowerItem.Lock) m.Items.Add(new Separator());
                }
                ShowSubmenu(m, arrow, focusFirst, horizontalOffset: 0);
            }
            catch (Exception ex)
            {
                Log.Error("Opening the power menu failed", ex);
            }
        }
        arrow.Invoked = () => OpenPowerMenu(false);
        arrow.OpenSubmenuFromKeyboard = () => OpenPowerMenu(true);
        Grid.SetColumn(arrow, 1);
        grid.Children.Add(arrow);
        _rightRows.Add(arrow);

        border.Child = grid;
        return border;
    }

    private Border MakeSeparator(MenuTheme? theme = null) => new()
    {
        Height = 1,
        Background = (theme ?? _theme).Separator,
        Margin = new Thickness(12, 5, 12, 5),
        IsHitTestVisible = false,
    };

    private TextBlock MakeHeader(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        FontSize = M.Font(12),
        Foreground = _theme.SecondaryForeground,
        Margin = new Thickness(16, 8, 12, 4),
    };

    // =========================================================================================
    // Views

    /// <summary>Changes the view because the user asked for it.</summary>
    private void SwitchView(View v)
    {
        ShowView(v);
        Announce(_view == View.AllPrograms ? L.T("All Programs") : L.T("Pinned and recent programs"));
    }

    private void ShowView(View v)
    {
        if (v == View.AllPrograms && !_settings.StartMenu.ShowAllPrograms) v = View.Main;
        if (v == View.AllPrograms && _allDirty) BuildAllPrograms();
        _view = v;
        Select(null);
        _leftHost.Child = v switch
        {
            View.AllPrograms => _allScroll,
            View.Search => _searchScroll,
            _ => _mainScroll,
        };
        if (v == View.AllPrograms) _allScroll.ScrollToTop();
        bool showToggle = v != View.Search && _settings.StartMenu.ShowAllPrograms;
        _toggleRow.Visibility = showToggle ? Visibility.Visible : Visibility.Collapsed;
        _toggleSeparator.Visibility = showToggle ? Visibility.Visible : Visibility.Collapsed;
        if (v == View.AllPrograms)
        {
            _toggleRow.Label.Text = L.T("Back");
            _toggleRow.SetChevron(MenuRow.ChevronLeft);
        }
        else
        {
            _toggleRow.Label.Text = L.T("All Programs");
            _toggleRow.SetChevron(MenuRow.ChevronRight);
        }
        _toggleRow.IsNew = v == View.Main && _anyNewPrograms;
    }

    /// <summary>Main view rows are reused between opens unless something changed or they are this old.</summary>
    private const long MainViewMaxAgeMs = 60_000;

    private void ResetView()
    {
        if (_search.Text.Length > 0) _search.Text = "";
        // Recent programs' order decays with time and pinned targets can disappear: rebuild now and then
        // even when nothing reported a change.
        if (_mainDirty || Environment.TickCount64 - _mainBuiltTick > MainViewMaxAgeMs || _mainPanel.Children.Count == 0)
            RebuildMainView();
        ShowView(View.Main);
    }

    /// <summary>One row of the main view. Compared by value to see whether a rebuild would change anything.</summary>
    private sealed record MainItem(string Path, string Name, RowContext Context, bool Unavailable);

    private List<MainItem> _mainShown = new();

    /// <summary>What the main view should list now: pinned programs, then recent ones.</summary>
    private List<(MainItem item, AppEntry entry)> MainItems()
    {
        var list = new List<(MainItem, AppEntry)>();
        var s = _settings.StartMenu;
        var snap = _index.Snapshot;
        void Add(AppEntry e, RowContext ctx, bool unavailable) => list.Add((new MainItem(e.Path, e.Name, ctx, unavailable), e));

        var pinnedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Pinned list switched off: pinned programs are not excluded from the recent list either.
        foreach (var p in s.ShowPinned ? s.PinnedItems ?? new List<string>() : new List<string>())
        {
            if (string.IsNullOrWhiteSpace(p) || !pinnedPaths.Add(p)) continue;
            Add(Resolve(p, null, snap), RowContext.Pinned, IsPinnedTargetMissing(p, snap));
        }
        if (!RecentsOn) return list;
        // Ask for extra candidates: entries whose target is gone are skipped below.
        int recent = 0;
        foreach (var r in _recents.Top(s.RecentProgramsCount * 2 + 10, pinnedPaths))
        {
            if (recent >= s.RecentProgramsCount) break;
            // Same check as pinned items: drops deleted files and uninstalled Store apps (once the
            // index has loaded) without touching network drives, where File.Exists can hang the menu.
            if (string.IsNullOrWhiteSpace(r.Path) || IsPinnedTargetMissing(r.Path, snap)) continue;
            Add(Resolve(r.Path, r.Name, snap), RowContext.Recent, false);
            recent++;
        }
        return list;
    }

    private bool RecentsOn => _settings.StartMenu is { ShowRecentPrograms: true, RecentProgramsCount: > 0 };

    /// <summary>
    /// The index changed while the menu is open: update names and missing programs. Usually nothing changed for
    /// these rows, and then they stay as they are, so the highlight and a click in progress are not lost.
    /// </summary>
    private void RefreshMainView()
    {
        if (MainItems().Select(i => i.item).SequenceEqual(_mainShown))
        {
            _mainDirty = false;
            return;
        }
        var selected = _selected is { Payload: AppEntry e } row && IsInPanel(row, _mainPanel) ? e : null;
        RebuildMainView();
        if (selected != null) Select(RowFor(_mainPanel, selected.Path));
    }

    private static MenuRow? RowFor(Panel panel, string path) => panel.Children.OfType<MenuRow>()
        .FirstOrDefault(r => r.Payload is AppEntry e && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    private void RebuildMainView()
    {
        // The rows are about to be replaced: a selection on one of them would keep pointing at a
        // detached row, and Enter would then launch it (e.g. a recent item just removed from the list).
        if (_selected != null && IsInPanel(_selected, _mainPanel)) Select(null);
        if (_lastLeftRow != null && IsInPanel(_lastLeftRow, _mainPanel)) _lastLeftRow = null;
        _mainPanel.Children.Clear();
        _pinnedRows.Clear();
        _mainDirty = false;
        _mainBuiltTick = Environment.TickCount64;
        var s = _settings.StartMenu;
        var items = MainItems();
        _mainShown = items.Select(i => i.item).ToList();
        var labels = AppIndex.Labels(items.Select(i => i.entry).ToList());

        for (int i = 0; i < items.Count; i++)
        {
            var (item, entry) = items[i];
            if (i > 0 && item.Context != items[i - 1].item.Context) _mainPanel.Children.Add(MakeSeparator());
            var row = CreateAppRow(entry, LargeIcon, item.Context, unavailable: item.Unavailable, label: labels[i]);
            if (item.Context == RowContext.Pinned)
            {
                row.Label.FontWeight = FontWeights.SemiBold;
                _pinnedRows.Add(row);
            }
            _mainPanel.Children.Add(row);
        }
        AttachRecentFiles();

        if (_mainPanel.Children.Count == 0)
        {
            string text = !RecentsOn
                ? (s.ShowPinned ? L.T("Right-click a program to pin it here.") : "")
                : s.ShowPinned && s.ShowAllPrograms
                    ? L.T("Programs you open from this menu appear here.\n\nRight-click a program in All Programs to pin it.")
                    : L.T("Programs you open from this menu appear here.");
            if (text.Length > 0)
            _mainPanel.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = _theme.SecondaryForeground,
                Margin = new Thickness(18, 14, 18, 0),
            });
        }
    }

    /// <summary>
    /// True when a pinned item's target is known to be gone: a deleted .lnk/.exe, or an AppsFolder id
    /// that the (fully loaded) app index no longer lists. Anything that cannot be checked cheaply and
    /// safely on the UI thread (network paths, AppsFolder before indexing finished) counts as present.
    /// </summary>
    private static bool IsInPanel(FrameworkElement row, Panel panel)
    {
        for (DependencyObject? d = row.Parent; d != null; d = (d as FrameworkElement)?.Parent)
            if (d == panel) return true;
        return false;
    }

    private static bool IsPinnedTargetMissing(string path, IndexSnapshot snap)
    {
        try
        {
            if (path.StartsWith(AppIndex.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!snap.CanCheckAppsFolder) return false;
                return !snap.AppsFolderNames.ContainsKey(path) && !snap.ByPath.ContainsKey(path);
            }
            if (snap.ByPath.ContainsKey(path)) return false; // just indexed
            return Path.IsPathRooted(path) && PathCheck.IsMissing(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not check pinned item '{path}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Finds an indexed entry for a path or creates a stand-alone one.</summary>
    private static AppEntry Resolve(string path, string? name, IndexSnapshot snap)
    {
        if (snap.ByPath.TryGetValue(path, out var e)) return e;
        if (path.StartsWith(AppIndex.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string? known = snap.AppsFolderNames.GetValueOrDefault(path) ?? name;
            return new AppEntry(string.IsNullOrWhiteSpace(known) ? AppIndex.NameFromAppId(path) : known, path, AppKind.StoreApp);
        }
        string display = name ?? "";
        if (display.Length == 0)
        {
            try
            {
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !PathCheck.MayBlock(path) && File.Exists(path))
                    display = FileVersionInfo.GetVersionInfo(path).FileDescription ?? "";
            }
            catch { }
            if (string.IsNullOrWhiteSpace(display)) display = Path.GetFileNameWithoutExtension(path);
        }
        var kind = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? AppKind.Program : AppKind.Shortcut;
        return new AppEntry(display, path, kind);
    }

    private MenuRow CreateAppRow(AppEntry e, int iconSize, RowContext ctx, int depth = 0, bool unavailable = false, string? label = null)
    {
        // Pinned and recent programs get an arrow later, once their recent files are known.
        var row = new MenuRow(_theme, HoverSelect, label ?? e.Name, iconSize, ctx == RowContext.Other ? null : MenuRow.ChevronRight)
            { Payload = e, Depth = depth, ChevronVisible = false };
        if (depth > 0) row.Margin = new Thickness(6 + depth * 16, 1, 6, 1);
        RequestIcon(row, e.IconSource, iconSize);
        if (unavailable)
        {
            row.MarkUnavailable(UnavailableText);
            row.Invoked = () => LaunchUnavailable(row, e);
            row.ContextMenuFactory = () => BuildUnavailableContextMenu(e);
            return row;
        }
        row.Invoked = () => LaunchEntry(e, false);
        row.ContextMenuFactory = () => BuildAppContextMenu(e, ctx);
        if (e.CanPin && _settings.StartMenu.ShowPinned) row.DragStarted = () => DragProgram(row, e);
        return row;
    }

    /// <summary>A pinned item whose target is gone: launch it only if it came back, else explain.</summary>
    private void LaunchUnavailable(MenuRow row, AppEntry e)
    {
        try
        {
            if (!IsPinnedTargetMissing(e.Path, _index.Snapshot))
            {
                LaunchEntry(e, false);
                return;
            }
            Log.Warn($"Pinned item '{e.Name}' is no longer available ({e.Path})");
            row.FlashToolTip();
        }
        catch (Exception ex)
        {
            Log.Error($"Launching unavailable item '{e.Path}' failed", ex);
        }
    }

    private ContextMenu BuildUnavailableContextMenu(AppEntry e)
    {
        var m = _menus.Create();
        m.Items.Add(_menus.Item(L.T("Remove from list"), () => SetPinned(e.Path, false), bold: true));
        AddPinnedMoveItems(m, e);
        return m;
    }

    private void AddPinnedMoveItems(ContextMenu m, AppEntry e)
    {
        var order = PinnedOrder();
        int idx = order.FindIndex(p => string.Equals(p, e.Path, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && order.Count > 1)
        {
            m.Items.Add(_menus.Item(L.T("Move up"), () => MovePinned(e.Path, -1), enabled: idx > 0));
            m.Items.Add(_menus.Item(L.T("Move down"), () => MovePinned(e.Path, +1), enabled: idx < order.Count - 1));
            if (idx > 1)
                m.Items.Add(_menus.Item(L.T("Move to top"), () => MovePinned(e.Path, -idx)));
        }
    }

    private ContextMenu BuildAppContextMenu(AppEntry e, RowContext ctx)
    {
        var m = _menus.Create();
        m.Items.Add(_menus.Item(L.T("Open"), () => LaunchEntry(e, false), bold: true));
        if (e.CanRunAsAdmin)
            m.Items.Add(_menus.Item(L.T("Run as administrator"), () => LaunchEntry(e, true)));
        if (e.HasFileLocation)
            m.Items.Add(_menus.Item(L.T("Open file location"), () => HideAndOpen(() => Launcher.OpenFileLocation(e.Path), e.Path)));
        bool canPin = e.CanPin && _settings.StartMenu.ShowPinned; // no pin commands while pins are not shown
        if (canPin || ctx == RowContext.Recent) m.Items.Add(new Separator());
        if (canPin)
        {
            bool pinned = (_settings.StartMenu.PinnedItems ?? new List<string>())
                .Any(p => string.Equals(p, e.Path, StringComparison.OrdinalIgnoreCase));
            m.Items.Add(pinned
                ? _menus.Item(L.T("Unpin from Start menu"), () => SetPinned(e.Path, false))
                : _menus.Item(L.T("Pin to Start menu"), () => SetPinned(e.Path, true)));
        }
        if (ctx == RowContext.Pinned) AddPinnedMoveItems(m, e);
        if (ctx == RowContext.Recent)
            m.Items.Add(_menus.Item(L.T("Remove from this list"), () => { _recents.Remove(e.Path); RebuildMainView(); }));
        return m;
    }

    /// <summary>Pinned paths in display order (blank and duplicate entries dropped, as RebuildMainView does).</summary>
    private List<string> PinnedOrder()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var p in _settings.StartMenu.PinnedItems ?? new List<string>())
            if (!string.IsNullOrWhiteSpace(p) && seen.Add(p)) list.Add(p);
        return list;
    }

    /// <summary>Moves a pinned item by <paramref name="delta"/> places and keeps it highlighted.</summary>
    private void MovePinned(string path, int delta)
    {
        try
        {
            var order = PinnedOrder();
            int idx = order.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            int target = Math.Clamp(idx + delta, 0, order.Count - 1);
            if (target == idx) return;
            string item = order[idx];
            order.RemoveAt(idx);
            order.Insert(target, item);
            var list = _settings.StartMenu.PinnedItems ??= new List<string>();
            list.Clear();
            list.AddRange(order);
            _settings.Save(); // raises Saved -> controller -> ApplySettings (state is preserved)
        }
        catch (Exception ex)
        {
            Log.Error("Reordering pinned items failed", ex);
        }
        RebuildMainView();
        // Re-select the moved row once the settings-triggered rebuild has run, for keyboard users.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            try
            {
                if (!IsVisible || _view != View.Main) return;
                foreach (UIElement child in _mainPanel.Children)
                {
                    if (child is MenuRow { Payload: AppEntry pe } row
                        && string.Equals(pe.Path, path, StringComparison.OrdinalIgnoreCase))
                    {
                        SelectByKeyboard(row);
                        break;
                    }
                }
            }
            catch { }
        }));
    }

    private void SetPinned(string path, bool pin)
    {
        try
        {
            var list = _settings.StartMenu.PinnedItems ??= new List<string>();
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (pin) list.Add(path);
            _settings.Save(); // raises Saved -> controller -> ApplySettings
        }
        catch (Exception ex)
        {
            Log.Error("Saving pinned items failed", ex);
        }
        RebuildMainView();
    }

    private void LaunchEntry(AppEntry e, bool admin) => HideAndOpen(() =>
    {
        if (!Launcher.Launch(e, admin)) return;
        // Recent programs switched off: no list of what was opened is kept either.
        if (RecentsOn) _recents.Record(e);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _mainDirty = true;
            if (!_newPrograms.MarkStarted(e.Path)) return;
            CountNewPrograms();
            _allDirty = true;
        }));
    }, e.Path, e.Link?.Path);

    private const int ASFW_ANY = -1;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>
    /// Closes the menu, then opens something. In that order because starting a program can take seconds (a security
    /// prompt, a scan, a sleeping disk) and the menu, which stays on top of everything, would sit there frozen.
    /// </summary>
    /// <param name="paths">What it opens, when it starts something and touches no window of ours. Then it runs on its
    /// own thread, so that a slow start can't keep the menu from opening again.</param>
    private void HideAndOpen(Action open, params string?[] paths)
    {
        // Hiding hands the foreground to another window. Without this, Windows could then refuse to bring what we
        // open to the front.
        AllowSetForegroundWindow(ASFW_ANY);
        HideMenu();
        void Run()
        {
            try { open(); }
            catch (Exception ex) { Log.Error("Opening an item from the Start menu failed", ex); }
        }
        if (paths.Length > 0) Launcher.OnOwnThread(Run);
        else Run();
    }

    // ---- Newly installed programs ----------------------------------------------------------

    private bool _anyNewPrograms;

    private void UpdateNewPrograms()
    {
        var snap = _index.Snapshot;
        if (!_settings.StartMenu.HighlightNewPrograms)
        {
            _newPrograms.Forget();
            _newProgramsFor = null;
            return;
        }
        if (!snap.IsLoaded || snap == _newProgramsFor) return;
        if (_newPrograms.Update(snap)) _newProgramsFor = snap;
        CountNewPrograms();
    }

    private void CountNewPrograms() =>
        _anyNewPrograms = _settings.StartMenu.HighlightNewPrograms && _index.Snapshot.Apps.Any(a => _newPrograms.IsNew(a.Path));

    private bool IsNew(AppEntry e) => _anyNewPrograms && _newPrograms.IsNew(e.Path);
    private bool HasNew(FolderNode f) => _anyNewPrograms && (f.Items.Any(IsNew) || f.Folders.Any(HasNew));

    // ---- Recent files of a program ---------------------------------------------------------

    private int _recentFilesSeq;

    /// <summary>Adds an arrow with the files last opened to every program in the main view that has some.</summary>
    private void AttachRecentFiles()
    {
        int seq = ++_recentFilesSeq;
        if (!_settings.StartMenu.ShowRecentFiles) return;
        var rows = _mainPanel.Children.OfType<MenuRow>().Where(r => !r.IsUnavailable && r.Payload is AppEntry { AppId: not null })
            .Select(r => (row: r, entry: (AppEntry)r.Payload!)).ToList();
        if (rows.Count == 0) return;
        RecentFiles.Read(rows.Select(r => r.entry.AppId!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), lists =>
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (seq != _recentFilesSeq) return; // the rows were replaced meanwhile
                foreach (var (row, entry) in rows)
                    if (lists.TryGetValue(entry.AppId!, out var files)) EnableRecentFiles(row, entry, files);
            })));
    }

    private void EnableRecentFiles(MenuRow row, AppEntry e, List<string> files)
    {
        row.ChevronVisible = true;
        row.ChevronInvoked = () => OpenRecentFiles(row, e, files, focusFirst: false);
        row.OpenSubmenuFromKeyboard = () => OpenRecentFiles(row, e, files, focusFirst: true);
        if (!_settings.StartMenu.OpenSubmenusOnHover) return;
        row.Hovered = () => StartHover(row, () => OpenRecentFiles(row, e, files, focusFirst: false));
        row.HoverEnded = () => CancelHover(row);
    }

    private void OpenRecentFiles(MenuRow row, AppEntry e, List<string> files, bool focusFirst)
    {
        _hoverTimer.Stop();
        if (_openSubmenu is { IsOpen: true } open && open.PlacementTarget == row)
        {
            if (focusFirst) FocusFirstItem(open);
            return;
        }
        try
        {
            var m = _menus.Create();
            m.Items.Add(_menus.Item(L.T("Recent files"), null, enabled: false));
            foreach (var file in files)
            {
                string name = Path.GetFileName(file.TrimEnd('\\'));
                // No icon from a server: opening this list must not contact every server a file was once opened from.
                var item = _menus.Item(name.Length > 0 ? name : file, () => OpenRecentFile(e, file), PathCheck.MayBlock(file) ? null : file);
                item.ToolTip = MenuRow.MakeToolTip(_theme, file);
                ToolTipService.SetPlacement(item, ToTheRight); // at the pointer it covered the next file
                m.Items.Add(item);
            }
            ShowSubmenu(m, row, focusFirst, horizontalOffset: 2);
        }
        catch (Exception ex) { Log.Error("Opening a list of recent files failed", ex); }
    }

    private void OpenRecentFile(AppEntry e, string file)
    {
        string? program = RecentFiles.ProgramFor(e);
        HideAndOpen(() =>
        {
            if (program != null && File.Exists(program)) Launcher.Launch(program, "\"" + file + "\"", name: Path.GetFileName(file));
            else Launcher.Launch(file, name: Path.GetFileName(file));
        }, file, program);
    }

    // ---- Dragging programs to pin and reorder them -----------------------------------------

    private const string DragFormat = "EzShell.Program";
    private readonly List<MenuRow> _pinnedRows = new();
    private Border? _dropMarker;
    private string? _dragged;       // path of the program being dragged
    private POINT _dragStart;
    private double _dragRowHeight;  // physical pixels
    private bool _draggedFar;       // more than a row away at some point: meant as a drag, not a shaky click
    private int _dropIndex;         // -1 = not dropped in the pinned list

    /// <summary>
    /// Runs until the mouse button is released. Dropping in the pinned list pins or moves the program there; a
    /// shortcut can also be dropped on the desktop or a folder, which copies it. Never offers "move": that would take
    /// the shortcut out of the Start menu for good.
    /// </summary>
    private void DragProgram(MenuRow row, AppEntry e)
    {
        if (_dragged != null || !GetCursorPos(out _dragStart)) return;
        _dragged = e.Path;
        _dragRowHeight = row.ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY;
        _draggedFar = false;
        _dropIndex = -1;
        bool cancelled = false;
        var from = _view;
        double offset = _allScroll.VerticalOffset;
        void Feedback(object _, GiveFeedbackEventArgs args) => WatchDrag();
        void Continue(object _, QueryContinueDragEventArgs args) => cancelled |= args.EscapePressed;
        try
        {
            CancelPendingHover();
            CloseSubmenu();
            var data = new DataObject(DragFormat, e.Path);
            if (e.Kind == AppKind.Shortcut && !PathCheck.MayBlock(e.Path) && File.Exists(e.Path))
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { e.Path });
            GiveFeedback += Feedback;
            QueryContinueDrag += Continue;
            var result = DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Link);
            RemoveDropMarker();
            if (!IsVisible) return;
            if (_dropIndex >= 0)
            {
                // Only now: pinning rebuilds the menu, which must not happen inside the drag.
                if (_search.Text.Length > 0) _search.Text = "";
                PinAt(e.Path, _dropIndex);
                return;
            }
            if (!_draggedFar && !cancelled)
            {
                LaunchEntry(e, false); // the hand moved a little during a click
                return;
            }
            if (result != DragDropEffects.None && !_droppedHere)
            {
                HideMenu(); // dropped on the desktop or in a folder
                return;
            }
            if (_view == from) return;
            ShowView(from);
            if (from == View.Search) RequestFiles(); // files found during the drag had no list to go to
            if (from != View.AllPrograms) return;
            _allScroll.UpdateLayout();
            _allScroll.ScrollToVerticalOffset(offset);
        }
        catch (Exception ex) { Log.Error("Dragging a program failed", ex); }
        finally
        {
            GiveFeedback -= Feedback;
            QueryContinueDrag -= Continue;
            _dragged = null;
            _droppedHere = false;
            RemoveDropMarker();
        }
    }

    private bool _droppedHere;

    /// <summary>Goes to the pinned programs once the drag is certainly one.</summary>
    private void WatchDrag()
    {
        if (_draggedFar || !GetCursorPos(out var p)) return;
        if (Math.Max(Math.Abs(p.X - _dragStart.X), Math.Abs(p.Y - _dragStart.Y)) < _dragRowHeight) return;
        _draggedFar = true;
        if (_view != View.Main) ShowView(View.Main);
    }

    /// <summary>
    /// Where the program would go in the pinned list, or -1. Close to where the drag started only a pinned program
    /// that would change its place counts.
    /// </summary>
    private int DropIndex(DragEventArgs e)
    {
        if (_dragged == null || _view != View.Main) return -1;
        int index = 0; // anywhere below the list means the end
        while (index < _pinnedRows.Count && e.GetPosition(_pinnedRows[index]).Y >= _pinnedRows[index].ActualHeight / 2) index++;
        var order = PinnedOrder();
        bool pinned = order.Contains(_dragged, StringComparer.OrdinalIgnoreCase);
        bool changes = PinList.Move(order, _dragged, index);
        return changes && (_draggedFar || pinned) ? index : -1;
    }

    private void OnPinDragOver(object sender, DragEventArgs e)
    {
        if (_dragged == null || !e.Data.GetDataPresent(DragFormat)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.Link;
        int index = DropIndex(e);
        if (index < 0) RemoveDropMarker();
        else ShowDropMarker(index);
    }

    private void OnPinDrop(object sender, DragEventArgs e)
    {
        if (_dragged == null || !e.Data.GetDataPresent(DragFormat)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.Link;
        _droppedHere = true;
        _dropIndex = DropIndex(e);
    }

    /// <summary>A line where the program would go.</summary>
    private void ShowDropMarker(int index)
    {
        // Negative margins: the line takes no room, so the rows don't shift under the pointer.
        _dropMarker ??= new Border { Height = 2, Margin = new Thickness(10, -1, 10, -1), IsHitTestVisible = false };
        _dropMarker.Background = _theme.HoverOutline;
        RemoveDropMarker();
        int at = _pinnedRows.Count == 0 ? 0
            : index < _pinnedRows.Count ? _mainPanel.Children.IndexOf(_pinnedRows[index]) : _mainPanel.Children.IndexOf(_pinnedRows[^1]) + 1;
        _mainPanel.Children.Insert(at, _dropMarker);
    }

    private void RemoveDropMarker()
    {
        if (_dropMarker?.Parent is Panel p) p.Children.Remove(_dropMarker);
    }

    private void PinAt(string path, int index)
    {
        try
        {
            var order = PinnedOrder();
            if (!PinList.Move(order, path, index)) return;
            var list = _settings.StartMenu.PinnedItems ??= new List<string>();
            list.Clear();
            list.AddRange(order);
            _settings.Save(); // raises Saved -> controller -> ApplySettings
        }
        catch (Exception ex) { Log.Error("Saving pinned items failed", ex); }
        RebuildMainView();
    }

    // ---- All Programs tree -----------------------------------------------------------------

    private void BuildAllPrograms()
    {
        _allPanel.Children.Clear();
        AddFolderChildren(_allPanel, _index.Snapshot.Root, 0);
        if (_allPanel.Children.Count == 0)
            _allPanel.Children.Add(new TextBlock
            {
                Text = L.T("Loading programs..."),
                Foreground = _theme.SecondaryForeground,
                Margin = new Thickness(18, 12, 18, 0),
            });
        _allDirty = _index.Snapshot.Apps.Count == 0;
    }

    private void AddFolderChildren(Panel panel, FolderNode node, int depth)
    {
        var labels = AppIndex.Labels(node.Items);
        var folders = node.Folders.Select(f => (name: f.Name, folder: (FolderNode?)f, item: (AppEntry?)null));
        var items = node.Items.Select((item, i) => (name: labels[i], folder: (FolderNode?)null, item: (AppEntry?)item));
        var all = _settings.StartMenu.AllProgramsFoldersFirst
            ? folders.Concat(items).ToList()
            : folders.Concat(items).OrderBy(x => x.name, StringComparer.CurrentCultureIgnoreCase).ToList();

        foreach (var (name, folder, item) in all)
        {
            if (folder != null)
            {
                var child = new StackPanel { Visibility = Visibility.Collapsed };
                var state = new FolderState(folder, child, depth + 1);
                var row = new MenuRow(_theme, HoverSelect, folder.Name, SmallIcon, MenuRow.ChevronRight) { Payload = state, Depth = depth, Expanded = false };
                if (depth > 0) row.Margin = new Thickness(6 + depth * 16, 1, 6, 1);
                if (folder.Directories.Count > 0) RequestIcon(row, folder.Directories[0], SmallIcon);
                row.IsNew = HasNew(folder);
                row.Invoked = () => ToggleFolder(row, state, null);
                row.ContextMenuFactory = () =>
                {
                    var m = _menus.Create();
                    m.Items.Add(_menus.Item(state.Expanded ? L.T("Collapse") : L.T("Expand"), () => ToggleFolder(row, state, null), bold: true));
                    foreach (var dir in state.Node.Directories)
                    {
                        string d = dir;
                        bool common = d.StartsWith(AppIndex.CommonPrograms, StringComparison.OrdinalIgnoreCase);
                        m.Items.Add(_menus.Item(common ? L.T("Open all users folder") : L.T("Open folder"), () => HideAndOpen(() => Launcher.OpenFolder(d))));
                    }
                    if (state.Node.Directories.Count > 0)
                    {
                        m.Items.Add(new Separator());
                        bool several = state.Node.Directories.Count > 1;
                        foreach (var dir in state.Node.Directories)
                        {
                            string d = dir;
                            bool common = d.StartsWith(AppIndex.CommonPrograms, StringComparison.OrdinalIgnoreCase);
                            m.Items.Add(_menus.Item(several && common ? L.T("Add all users folder to Start menu") : L.T("Add folder to Start menu"),
                                                    () => AddCustomFolder(d)));
                        }
                    }
                    return m;
                };
                panel.Children.Add(row);
                panel.Children.Add(child);
            }
            else if (item != null)
            {
                var row = CreateAppRow(item, SmallIcon, RowContext.Other, depth, label: name);
                row.IsNew = IsNew(item);
                panel.Children.Add(row);
            }
        }
    }

    private void ToggleFolder(MenuRow row, FolderState state, bool? expand, bool bringIntoView = true)
    {
        bool target = expand ?? !state.Expanded;
        if (target == state.Expanded) return;
        if (target && !state.Built)
        {
            AddFolderChildren(state.Panel, state.Node, state.Depth);
            state.Built = true;
        }
        state.Expanded = target;
        state.Panel.Visibility = target ? Visibility.Visible : Visibility.Collapsed;
        row.SetChevron(target ? MenuRow.ChevronDown : MenuRow.ChevronRight);
        row.Expanded = target;
        if (row.IsSelected) Announce(row);
        if (target && bringIntoView)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (state.Panel.Children.Count > 0 && state.Panel.Children[^1] is FrameworkElement last) last.BringIntoView();
                row.BringIntoView();
            }));
    }

    // ---- Search ----------------------------------------------------------------------------

    private void OnSearchChanged()
    {
        _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool empty = string.IsNullOrWhiteSpace(_search.Text); // only spaces: nothing to search for yet
        if (!_settings.StartMenu.ShowSearchBox) UpdateSearchHost();
        _searchMoved = false;
        RequestFiles();
        _files = empty ? new() : FileSearch.StillMatching(_files, _search.Text);
        if (empty)
        {
            if (_view == View.Search) ShowView(_viewBeforeSearch);
            return;
        }
        if (_view != View.Search)
        {
            _viewBeforeSearch = _view;
            ShowView(View.Search);
        }
        UpdateSearchResults();
    }

    private void OnFilesFound(string text, List<AppEntry> files)
    {
        if (!IsVisible || _view != View.Search || _search.Text != text) return;
        bool changed = !files.Select(e => e.Path).SequenceEqual(_files.Select(e => e.Path));
        _files = files;
        if (_searchMessage != null) UpdateSearchResults(sameText: true);
        else if (changed)
        {
            FillFiles(); // only these: the other rows may be about to be clicked
            // The files were all there was, and they are gone: say that nothing matches instead of an empty list.
            if (FileSearch.LeavesNothing(files.Count, _shownResults.Count)) UpdateSearchResults(sameText: true);
        }
    }

    private void RequestFiles() => _fileSearch.Request(_settings.StartMenu.SearchIncludesFiles ? _search.Text : "");

    private StackPanel _filesPanel = new();

    private void FillFiles()
    {
        string? selected = _selected is { Payload: AppEntry was } old && IsInPanel(old, _filesPanel) ? was.Path : null;
        SuppressHoverUntilMouseMoves();
        if (selected != null) Select(null);
        _filesPanel.Children.Clear();
        if (_files.Count > 0) _filesPanel.Children.Add(MakeHeader(L.T("Files")));
        foreach (var e in _files)
        {
            var row = CreateAppRow(e, SearchIcon, RowContext.Other);
            row.ToolTip = MenuRow.MakeToolTip(_theme, e.Path);
            _filesPanel.Children.Add(row);
        }
        if (selected != null) Select(RowFor(_filesPanel, selected) ?? NavigableRows().FirstOrDefault());
    }

    /// <summary>The programs and settings the search panel shows, to see whether a new index changes anything.</summary>
    private List<string> _shownResults = new();
    /// <summary>Shown instead of results ("No items match your search.").</summary>
    private string? _searchMessage;

    /// <param name="sameText">Nothing was typed: files were found, or programs were installed or removed.</param>
    private void UpdateSearchResults(bool sameText = false)
    {
        string text = _search.Text;
        var snap = _index.Snapshot;
        var apps = AppIndex.Search(snap, text, _recents, 12, settings: false);
        var sets = _settings.StartMenu.SearchIncludesSettings
            ? AppIndex.Search(snap, text, _recents, 5, settings: true).Where(e => !AppIndex.IsListedAsProgram(e, apps)).ToList()
            : new List<AppEntry>();
        var command = _settings.StartMenu.SearchRunsCommands ? CommandResolver.Resolve(text) : null;
        if (command != null && apps.Any(command.Repeats)) command = null;
        bool commandFirst = command?.GoesFirst(text, apps.Concat(sets)) == true;
        string? message = apps.Count + sets.Count + _files.Count > 0 || commandFirst ? null
            : snap.Apps.Count == 0 ? L.T("Still indexing programs...")
            : _fileSearch.IsSearching ? L.T("Searching files...") : L.T("No items match your search.");

        var shown = apps.Concat(sets).Select(e => e.Path + "|" + e.Name).Append(message ?? "").ToList();
        // A program was installed or updated somewhere while the results are on screen: leave them alone unless they
        // change, and keep the highlight on the same item, or Enter would open another one.
        if (sameText && _searchPanel.Children.Count > 0 && shown.SequenceEqual(_shownResults)) return;
        var selected = sameText ? _selected : null;
        bool keepSelection = selected != null && _rightRows.Contains(selected);
        _shownResults = shown;
        _searchMessage = message;

        SuppressHoverUntilMouseMoves(); // or the new row under a resting pointer is what Enter opens
        _searchPanel.Children.Clear();
        if (!keepSelection) Select(null);

        if (commandFirst) _searchPanel.Children.Add(CreateAppRow(command!.Entry, SearchIcon, RowContext.Other));
        if (apps.Count > 0)
        {
            _searchPanel.Children.Add(MakeHeader(L.T("Programs")));
            var labels = AppIndex.Labels(apps);
            for (int i = 0; i < apps.Count; i++)
                _searchPanel.Children.Add(CreateAppRow(apps[i], SearchIcon, RowContext.Other, label: labels[i]));
        }
        if (sets.Count > 0)
        {
            _searchPanel.Children.Add(MakeHeader(L.T("Settings")));
            foreach (var e in sets) _searchPanel.Children.Add(CreateAppRow(e, SearchIcon, RowContext.Other));
        }
        _filesPanel = new StackPanel();
        FillFiles();
        _searchPanel.Children.Add(_filesPanel);
        if (message != null)
        {
            _searchPanel.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = _theme.SecondaryForeground,
                Margin = new Thickness(18, 12, 18, 6),
            });
        }

        _searchPanel.Children.Add(MakeSeparator());
        var more = new MenuRow(_theme, HoverSelect, L.T("See more results"), 0, MenuRow.ChevronRight, padding: new Thickness(12, 7, 10, 7));
        more.Invoked = () => HideAndOpen(() => Launcher.SearchInExplorer(text));
        _searchPanel.Children.Add(more);
        // Below everything, where Enter doesn't start it: "find my tax letter" is hardly a call of find.exe.
        if (command != null && !commandFirst) _searchPanel.Children.Add(CreateAppRow(command.Entry, SearchIcon, RowContext.Other));

        if (keepSelection) return;
        var keep = selected == null ? null
            : selected.Payload is AppEntry was ? RowFor(_searchPanel, was.Path) ?? RowFor(_filesPanel, was.Path)
            : _searchMoved ? more : null; // else it was highlighted only because there was nothing better
        Select(keep ?? NavigableRows()[0]);
        if (keep != null) return;
        _searchScroll.ScrollToTop();
        Announce(_selected, message, typing: true);
    }

    // ---- Selection and keyboard -----------------------------------------------------------

    /// <summary>The pointer entered or left a row.</summary>
    private void HoverSelect(MenuRow? row)
    {
        if (_view == View.Search) _searchMoved = true;
        Select(row);
    }

    private void Select(MenuRow? row)
    {
        if (_selected == row) return;
        if (_selected != null) _selected.IsSelected = false;
        _selected = row;
        _selectedByKeyboard = false;
        if (row != null)
        {
            row.IsSelected = true;
            if (_rightRows.Contains(row)) _lastRightRow = row;
            else _lastLeftRow = row;
        }
    }

    /// <summary>
    /// Tells a screen reader which row is highlighted. Keyboard focus never leaves the search box, so nothing else
    /// would: this sends a UI Automation notification from the box, which screen readers speak wherever their
    /// cursor is. Does nothing, and creates nothing, unless a program is listening for notifications.
    /// </summary>
    private void Announce(MenuRow? row, string? before = null, bool typing = false)
    {
        if (row == null || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        var rows = _rightRows.Contains(row) ? _rightRows : NavigableRows();
        string text = row.Describe(rows.IndexOf(row) + 1, rows.Count);
        Announce(before == null ? text : before + " " + text, typing);
    }

    private void Announce(string text, bool typing = false)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        try
        {
            // While moving through rows each one replaces the last, or holding an arrow key would queue them all up.
            // While typing the reader first finishes the letter it is echoing.
            UIElementAutomationPeer.CreatePeerForElement(_search)?.RaiseNotificationEvent(
                AutomationNotificationKind.Other,
                typing ? AutomationNotificationProcessing.MostRecent : AutomationNotificationProcessing.ImportantMostRecent,
                text, "EzShell.StartMenu.Row");
        }
        catch (Exception ex)
        {
            Log.Warn($"Announcing the highlighted row failed: {ex.Message}");
        }
    }

    private bool InRightColumn => _selected != null && _rightRows.Contains(_selected);

    /// <summary>Moves the keyboard selection into the right column (the item used last, else the first).</summary>
    private void EnterRightColumn()
    {
        if (_rightRows.Count == 0) return;
        // The account picture is above the first item but is not where people want to start.
        var target = _lastRightRow != null && _rightRows.Contains(_lastRightRow) ? _lastRightRow
            : _rightRows.FirstOrDefault(r => r != _accountRow) ?? _rightRows[0];
        SelectByKeyboard(target);
    }

    /// <summary>Moves the keyboard selection back to the left column (the row used last, else the first).</summary>
    private void LeaveRightColumn()
    {
        var rows = NavigableRows();
        if (rows.Count == 0)
        {
            Select(null);
            return;
        }
        var target = _lastLeftRow != null && rows.Contains(_lastLeftRow) ? _lastLeftRow : rows[0];
        SelectByKeyboard(target);
    }

    private void SelectByKeyboard(MenuRow row)
    {
        SuppressHoverUntilMouseMoves();
        Select(row);
        _selectedByKeyboard = true;
        _searchMoved = true;
        row.BringIntoView();
        Announce(row);
    }

    /// <summary>Keys while the selection is in the right column. Returns true if the key was used.</summary>
    private bool HandleRightColumnKey(Key key, bool shift)
    {
        var row = _selected!;
        int i = _rightRows.IndexOf(row);
        switch (key)
        {
            case Key.Down:
            case Key.Up:
                int next = (i + (key == Key.Down ? 1 : -1) + _rightRows.Count) % _rightRows.Count;
                SelectByKeyboard(_rightRows[next]);
                return true;
            case Key.Home:
            case Key.PageUp:
                SelectByKeyboard(_rightRows[0]);
                return true;
            case Key.End:
            case Key.PageDown:
                SelectByKeyboard(_rightRows[^1]);
                return true;
            case Key.Right:
                if (row.OpenSubmenuFromKeyboard != null) row.OpenSubmenuFromKeyboard();
                else if (i >= 0 && i + 1 < _rightRows.Count && _rightRows[i + 1].Parent == row.Parent
                         && row.Parent is Grid) SelectByKeyboard(_rightRows[i + 1]); // power button -> its arrow
                return true;
            case Key.Left:
                if (i > 0 && _rightRows[i - 1].Parent == row.Parent && row.Parent is Grid)
                    SelectByKeyboard(_rightRows[i - 1]); // power arrow -> power button
                else LeaveRightColumn();
                return true;
            case Key.Tab:
                LeaveRightColumn();
                return true;
            case Key.Enter:
            case Key.Space when _selectedByKeyboard: // else it's typed, with the pointer over "Shut down" perhaps
                _swallowSpace = key == Key.Space;
                if (row.OpenSubmenuFromKeyboard != null) row.OpenSubmenuFromKeyboard();
                else row.Invoked?.Invoke();
                return true;
            case Key.Escape:
                HideMenu();
                return true;
        }
        return false;
    }

    private bool _swallowSpace;
    private bool _selectedByKeyboard; // the highlight was moved there with the keyboard, not by the pointer

    /// <summary>
    /// Typing always goes to the search box. Normally it has keyboard focus already; if focus wandered
    /// off (e.g. after a submenu closed), send the character there.
    /// </summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        try
        {
            if (_swallowSpace && e.Text == " ")
            {
                _swallowSpace = false;
                e.Handled = true;
                return;
            }
            _swallowSpace = false;
            if (_search.IsKeyboardFocusWithin || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            _search.Text += e.Text;
            _search.CaretIndex = _search.Text.Length;
            FocusSearch();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Start menu text input failed: {ex.Message}");
        }
    }

    private List<MenuRow> NavigableRows()
    {
        var list = new List<MenuRow>();
        var panel = _view switch
        {
            View.AllPrograms => _allPanel,
            View.Search => _searchPanel,
            _ => _mainPanel,
        };
        Collect(panel, list);
        if (_view != View.Search && _toggleRow.Visibility == Visibility.Visible) list.Add(_toggleRow);
        return list;
    }

    private static void Collect(Panel panel, List<MenuRow> into)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (child is MenuRow r) into.Add(r);
            else if (child is Panel p) Collect(p, into);
        }
    }

    private void MoveSelection(int delta)
    {
        var rows = NavigableRows();
        if (rows.Count == 0) return;
        int i = _selected != null ? rows.IndexOf(_selected) : -1;
        int next = i < 0 ? (delta > 0 ? 0 : rows.Count - 1) : (i + delta + rows.Count) % rows.Count;
        SelectByKeyboard(rows[next]);
    }

    /// <summary>Home, End, Page Up and Page Down in the left column.</summary>
    private void JumpSelection(Key key)
    {
        var rows = NavigableRows();
        if (rows.Count == 0) return;
        double height = rows[0].ActualHeight + rows[0].Margin.Top + rows[0].Margin.Bottom;
        double view = (_leftHost.Child as ScrollViewer)?.ViewportHeight ?? 0;
        // One row less than fits, so the last row seen stays in view.
        int page = height > 0 ? Math.Max(1, (int)(view / height) - 1) : 1;
        int current = _selected != null ? rows.IndexOf(_selected) : -1;
        SelectByKeyboard(rows[JumpTarget(key, current, rows.Count, page)]);
    }

    /// <summary>The row to jump to; <paramref name="current"/> is -1 when none is highlighted.</summary>
    public static int JumpTarget(Key key, int current, int count, int page) => key switch
    {
        Key.Home => 0,
        Key.End => count - 1,
        Key.PageUp => Math.Max(0, current - page),
        _ => Math.Min(count - 1, Math.Max(current, 0) + page),
    };

    /// <summary>
    /// Keyboard navigation, searching and opening the menu put rows under a resting mouse pointer; WPF then raises
    /// MouseEnter on whatever row is now under it, which would yank the highlight away from the keyboard selection.
    /// Hover selection stays off until the pointer actually moves.
    /// </summary>
    private void SuppressHoverUntilMouseMoves()
    {
        try
        {
            if (GetCursorPos(out var p))
            {
                _hoverLockPoint = p;
                MenuRow.HoverSuppressed = true;
            }
        }
        catch { MenuRow.HoverSuppressed = false; }
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!MenuRow.HoverSuppressed) return;
        try
        {
            // Layout changes raise synthetic mouse moves at the same position: ignore those.
            if (GetCursorPos(out var p) && p.X == _hoverLockPoint.X && p.Y == _hoverLockPoint.Y) return;
            MenuRow.HoverSuppressed = false;
            // Hand the highlight to the row that is really under the pointer.
            DependencyObject? d = e.OriginalSource as DependencyObject;
            while (d != null && d is not MenuRow)
                d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            if (d is MenuRow row && row.IsMouseOver)
            {
                HoverSelect(row);
                row.Hovered?.Invoke(); // its MouseEnter was ignored
            }
        }
        catch
        {
            MenuRow.HoverSuppressed = false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            bool shift = (mods & ModifierKeys.Shift) != 0;
            if (key != Key.Space) _swallowSpace = false;

            // Esc closes an open submenu first (when it has keyboard focus it handles Esc itself).
            if (key == Key.Escape && _openSubmenu is { IsOpen: true })
            {
                CloseSubmenu();
                e.Handled = true;
                return;
            }
            // While searching, keys belong to the results: with the pointer resting on "Shut down", Enter would do that.
            if (InRightColumn && !_selectedByKeyboard && _search.Text.Length > 0) Select(null);
            if (InRightColumn && (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && HandleRightColumnKey(key, shift))
            {
                e.Handled = true;
                return;
            }

            switch (key)
            {
                case Key.Escape:
                    if (_search.Text.Length > 0) _search.Text = "";
                    else if (_view == View.AllPrograms) SwitchView(View.Main);
                    else HideMenu();
                    e.Handled = true;
                    break;
                case Key.Down:
                    MoveSelection(+1);
                    e.Handled = true;
                    break;
                case Key.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Home or Key.End when _search.Text.Length == 0: // else they move the caret
                case Key.PageUp or Key.PageDown:
                    JumpSelection(key);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (_selected?.Invoked != null) _selected.Invoked();
                    else if (_view == View.Search) { MoveSelection(+1); _selected?.Invoked?.Invoke(); }
                    e.Handled = true;
                    break;
                case Key.Right when _view == View.AllPrograms && _search.Text.Length == 0:
                    if (_selected?.Payload is FolderState fs) ToggleFolder(_selected, fs, true);
                    else EnterRightColumn(); // no expand action here: go to the right column
                    e.Handled = true;
                    break;
                case Key.Left when _view == View.AllPrograms && _search.Text.Length == 0:
                    if (_selected?.Payload is FolderState fs2 && fs2.Expanded) ToggleFolder(_selected, fs2, false);
                    else if (_selected == null || _selected.Depth == 0) SwitchView(View.Main);
                    e.Handled = true;
                    break;
                case Key.Right when _view == View.Main && _search.Text.Length == 0:
                    if (_selected == _toggleRow) SwitchView(View.AllPrograms);
                    else if (_selected?.OpenSubmenuFromKeyboard is { } openFiles) openFiles(); // Tab goes to the right column
                    else EnterRightColumn();
                    e.Handled = true;
                    break;
                case Key.Right when _view == View.Search && _selected != null
                                    && _search.SelectionLength == 0 && _search.CaretIndex >= _search.Text.Length:
                    // Only once the caret is at the end, so Right still moves through the search text.
                    EnterRightColumn();
                    e.Handled = true;
                    break;
                case Key.Apps:
                case Key.F10 when (Keyboard.Modifiers & ModifierKeys.Shift) != 0:
                    if (_selected != null)
                    {
                        _selected.BringIntoView();
                        _selected.ShowContextMenu(fromKeyboard: true);
                    }
                    e.Handled = true;
                    break;
                case Key.Tab:
                    if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) EnterRightColumn();
                    e.Handled = true;
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Start menu key handling failed", ex);
        }
    }

    // ---- Cascading folder menus ------------------------------------------------------------

    private void StartHover(MenuRow row, Action action)
    {
        _hoverRow = row;
        _hoverAction = action;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private void CancelHover(MenuRow row)
    {
        if (_hoverRow != row) return;
        _hoverTimer.Stop();
        _hoverAction = null;
        _hoverRow = null;
    }

    private void OpenFolderMenu(MenuRow row, RightItemDef def, bool focusFirst = false)
    {
        _hoverTimer.Stop();
        if (_openSubmenu != null && _openSubmenu.IsOpen && _openSubmenu.PlacementTarget == row)
        {
            if (focusFirst) FocusFirstItem(_openSubmenu);
            return;
        }
        try
        {
            var menu = _menus.Create();
            if (def.IsComputer)
            {
                _menus.FillDrives(menu);
            }
            else
            {
                var dir = def.Folder?.Invoke();
                if (string.IsNullOrEmpty(dir))
                {
                    HideAndOpen(def.Open);
                    return;
                }
                _menus.FillFolder(menu, dir);
            }
            ShowSubmenu(menu, row, focusFirst, horizontalOffset: 2);
        }
        catch (Exception ex)
        {
            Log.Error($"Opening the {def.Id} menu failed", ex);
        }
    }

    /// <summary>
    /// Beside something, on its right. With menus set to open towards the left (Windows does that on some touch PCs), WPF
    /// swaps the two sides.
    /// </summary>
    private static PlacementMode ToTheRight => SystemParameters.MenuDropAlignment ? PlacementMode.Left : PlacementMode.Right;

    /// <summary>
    /// Opens <paramref name="menu"/> to the right of <paramref name="owner"/> as the one open submenu
    /// (closing any other), and watches the pointer so resting on another row closes or replaces it.
    /// </summary>
    private void ShowSubmenu(ContextMenu menu, MenuRow owner, bool focusFirst, double horizontalOffset)
    {
        if (_openSubmenu != null && _openSubmenu != menu)
        {
            try { _openSubmenu.IsOpen = false; } catch { }
        }
        menu.PlacementTarget = owner;
        menu.Placement = ToTheRight; // else it covers the row it belongs to
        menu.HorizontalOffset = horizontalOffset;
        menu.Closed += (_, _) =>
        {
            owner.CloseSubmenu = null;
            if (_openSubmenu != menu) return;
            _openSubmenu = null;
            _submenuWatch.Stop();
            CancelPendingHover();
            // Keyboard focus may have been inside the submenu: give it back to the search box so
            // typing and the arrow keys keep working.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                try
                {
                    if (!IsVisible || _hiding || _openSubmenu != null) return;
                    FocusSearch();
                    Announce(_selected);
                }
                catch { }
            }));
        };
        menu.KeyDown += (_, e) => OnSubmenuKey(menu, owner, e);
        if (focusFirst) menu.Opened += (_, _) => FocusFirstItem(menu);
        _openSubmenu = menu;
        owner.CloseSubmenu = CloseSubmenu;
        menu.IsOpen = true;

        // Baseline: whatever the pointer rests on now (the owner when hover-opened, anything when
        // opened from the keyboard) does not count as "moved to another row".
        try { _polledRow = RowUnderPointer(out _polledOverWindow); }
        catch { _polledRow = owner; _polledOverWindow = true; }
        _submenuWatch.Stop();
        _submenuWatch.Start();
    }

    /// <summary>
    /// Keys WPF leaves unused in a context menu: it has no Home and End, and Left closes a submenu inside the menu but
    /// not the menu itself, which here is a submenu too. Such a submenu's Left never gets here: WPF has handled it.
    /// </summary>
    private void OnSubmenuKey(ContextMenu menu, MenuRow owner, KeyEventArgs e)
    {
        try
        {
            if (!menu.IsOpen) return;
            switch (e.Key)
            {
                case Key.Left:
                    // Before closing: the row under a resting pointer must not take the highlight when the menu lets go of
                    // the mouse. The row is gone if the list was rebuilt meanwhile.
                    if (owner.IsVisible) SelectByKeyboard(owner);
                    menu.IsOpen = false; // gives the focus back to the search box
                    e.Handled = true;
                    break;
                case Key.Home or Key.End:
                    // In the submenu the highlight is in, which can be one inside this menu.
                    var level = e.OriginalSource is MenuItem at ? ItemsControl.ItemsControlFromItemContainer(at) : null;
                    FocusItem(level ?? menu, last: e.Key == Key.End);
                    e.Handled = true;
                    break;
            }
        }
        catch (Exception ex) { Log.Warn($"A key in a submenu failed: {ex.Message}"); }
    }

    /// <summary>Highlights the first or last entry that can be chosen: no separator, heading or "Loading...".</summary>
    private static void FocusItem(ItemsControl menu, bool last)
    {
        var items = menu.Items.OfType<MenuItem>().Where(i => i.IsEnabled && i.Visibility == Visibility.Visible);
        (last ? items.LastOrDefault() : items.FirstOrDefault())?.Focus();
    }

    private void CloseSubmenu()
    {
        try
        {
            if (_openSubmenu != null) _openSubmenu.IsOpen = false;
        }
        catch (Exception ex)
        {
            Log.Warn($"Closing the submenu failed: {ex.Message}");
        }
    }

    /// <summary>Highlights the first enabled entry of an open menu so the arrow keys work in it.</summary>
    private void FocusFirstItem(ContextMenu menu)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            try
            {
                if (menu.IsOpen) FocusItem(menu, last: false);
            }
            catch { }
        }));
    }

    private void CancelPendingHover()
    {
        _hoverTimer.Stop();
        _hoverAction = null;
        _hoverRow = null;
    }

    /// <summary>The row under the mouse pointer, found by hit-testing (works while a menu has capture).</summary>
    private MenuRow? RowUnderPointer(out bool overWindow)
    {
        overWindow = false;
        if (_hwnd == IntPtr.Zero || !IsVisible || !GetCursorPos(out var p)) return null;
        IntPtr at = WindowFromPoint(p);
        if (at == IntPtr.Zero || (at != _hwnd && GetAncestor(at, GA_ROOT) != _hwnd)) return null;
        overWindow = true;
        var local = PointFromScreen(new Point(p.X, p.Y));
        DependencyObject? d = InputHitTest(local) as DependencyObject;
        while (d != null && d is not MenuRow)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as MenuRow;
    }

    private void PollSubmenuHover()
    {
        try
        {
            if (!IsVisible || _openSubmenu == null || !_openSubmenu.IsOpen)
            {
                _submenuWatch.Stop();
                return;
            }
            var row = RowUnderPointer(out bool overWindow);
            if (row == _polledRow && overWindow == _polledOverWindow) return;
            _polledRow = row;
            _polledOverWindow = overWindow;

            var owner = _openSubmenu.PlacementTarget as MenuRow;
            if (!overWindow)
            {
                // On the submenu itself (or outside): moving into the submenu keeps it open.
                CancelPendingHover();
                return;
            }
            if (row == null) return; // a gap between rows: keep whatever is pending
            if (row == owner)
            {
                CancelPendingHover(); // came back to the item that owns the submenu
                return;
            }
            if (row.Hovered != null)
            {
                // A row with its own hover submenu: opening it replaces this one after the delay.
                if (!(_hoverRow == row && _hoverTimer.IsEnabled)) row.Hovered();
                return;
            }
            var menu = _openSubmenu;
            StartHover(row, () => { if (_openSubmenu == menu) CloseSubmenu(); });
        }
        catch (Exception ex)
        {
            _submenuWatch.Stop();
            Log.Warn($"Submenu hover tracking failed: {ex.Message}");
        }
    }
}
