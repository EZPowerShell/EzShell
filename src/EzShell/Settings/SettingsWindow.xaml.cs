using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using EzShell.Core;
using EzShell.StartMenu;
using EzShell.Tweaks;

namespace EzShell.Settings;

public sealed record Choice(object Value, string Label)
{
    /// <summary>What a screen reader reads for an entry in a drop-down list.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The settings window. Changes are saved and applied automatically: every edit restarts a short debounce timer;
/// when it fires the settings are validated, saved (on the UI thread, so AppSettings.Saved listeners run there)
/// and the Windows tweaks are applied on a worker thread using a private copy of the settings, so further edits
/// never race with the worker. Undo steps back one saved state; "Revert all" returns to the state the window
/// opened with. Closing never prompts. The window holds no static references to itself, and its timer and
/// SystemEvents subscription end when it closes.
/// </summary>
public partial class SettingsWindow : Window
{
    private const string ReleasesUrl = "https://github.com/EZPowerShell/EzShell/releases";
    private const string RepoUrl = "https://github.com/EZPowerShell/EzShell";
    private const int MaxUndo = 30;

    private static readonly Choice[] OpenTargets =
    {
        new(OpenTarget.ClassicMenu, L.T("Classic menu")), new(OpenTarget.WindowsStart, L.T("Windows Start")),
    };

    private static readonly Choice[] PowerChoices =
    {
        new(PowerAction.ShutDown, L.T("Shut down")), new(PowerAction.Restart, L.T("Restart")), new(PowerAction.Sleep, L.T("Sleep")),
        new(PowerAction.Hibernate, L.T("Hibernate")), new(PowerAction.SignOut, L.T("Sign out")), new(PowerAction.Lock, L.T("Lock")),
    };

    private static readonly Choice[] ItemModes =
    {
        new(RightItemMode.Link, L.T("Link")), new(RightItemMode.Menu, L.T("Menu")), new(RightItemMode.Hidden, L.T("Hidden")),
    };

    /// <summary>For items with nothing to list: the Start menu shows them as a link even when set to Menu.</summary>
    private static readonly Choice[] ItemModesWithoutMenu =
        ItemModes.Where(c => !Equals(c.Value, RightItemMode.Menu)).ToArray();

    private static readonly (string Id, string Label)[] RightItems =
    {
        ("UserFolder", L.T("Personal folder")), ("Documents", L.T("Documents")), ("Pictures", L.T("Pictures")), ("Music", L.T("Music")),
        ("Videos", L.T("Videos")), ("Downloads", L.T("Downloads")), ("Computer", L.T("This PC")), ("Network", L.T("Network")),
        ("ControlPanel", L.T("Control Panel")), ("Settings", L.T("Settings")), ("DevicesAndPrinters", L.T("Devices and Printers")),
        ("DefaultPrograms", L.T("Default Programs")), ("Run", L.T("Run")),
    };

    private static readonly string[] PageNames =
        { L.T("Welcome"), L.T("Start menu"), L.T("Taskbar"), L.T("Explorer"), L.T("Advanced"), L.T("About") };

    private const int StartPage = 1;
    public const int AboutPage = 5;

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _saveTimer;
    private readonly SettingsWindowState? _placement;

    /// <summary>Settings as they were when the window opened ("Revert all").</summary>
    private string _openSnapshot = "";
    /// <summary>Settings as last saved; edits are detected by comparing against it.</summary>
    private string _lastSaved = "";
    /// <summary>Earlier saved states, newest last. Pins: going back to it also brings back its pinned programs.</summary>
    private readonly List<(string State, bool Pins)> _history = new();
    /// <summary>An import replaced the pinned programs since the window opened.</summary>
    private bool _pinsImported;

    private bool _pendingRestart;
    private List<string> _applyFailures = new();
    private string? _problem;
    private bool _busy;
    // Apply tracking is per process, not per window: the apply loop outlives a closed window, and a reopened
    // window must join it (never start a second loop that could apply an older copy after a newer one).
    private static bool s_applying;
    private static bool s_applyAgain;
    /// <summary>The live settings object the apply loop copies from (the app's single instance).</summary>
    private static AppSettings? s_live;
    /// <summary>The Explorer page as Windows has it, as last read or written. Only switches that differ from this are written.</summary>
    private static ExplorerSettings s_inWindows = new();
    /// <summary>Tweaks that couldn't be written; tried again with the next change.</summary>
    private static readonly HashSet<string> s_failedTweaks = new();
    /// <summary>The open window the apply loop reports to (null or closed: report nothing).</summary>
    private static SettingsWindow? s_owner;
    private static Task s_work = Task.CompletedTask;
    private bool _ready;
    private bool _suppress;
    private bool _closed;
    private bool _closeApproved;
    private bool _mica;
    private IntPtr _hwnd;
    private FrameworkElement[] _pages = Array.Empty<FrameworkElement>();
    private SettingRow? _highlighted;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        L.Apply(this);
        _pages = new FrameworkElement[] { PageWelcome, PageStart, PageTaskbar, PageExplorer, PageAdvanced, PageAbout };

        CbWinKey.ItemsSource = OpenTargets;
        CbStartBtn.ItemsSource = OpenTargets;
        CbSkin.ItemsSource = new Choice[]
        {
            new(MenuSkin.Modern, L.T("Like Windows 11")), new(MenuSkin.Aero, L.T("Windows 7 style blue glass")),
            new(MenuSkin.Classic, L.T("Classic gray")), new(MenuSkin.Custom, L.T("Your own colors")),
        };
        CbTheme.ItemsSource = new Choice[]
        {
            new(MenuThemeMode.Auto, L.T("Match Windows")), new(MenuThemeMode.Light, L.T("Light")), new(MenuThemeMode.Dark, L.T("Dark")),
        };
        CbSize.ItemsSource = new Choice[]
        {
            new(MenuSize.Compact, L.T("Compact")), new(MenuSize.Normal, L.T("Normal")), new(MenuSize.Large, L.T("Large")),
        };
        CbPower.ItemsSource = PowerChoices;
        CbAppearance.ItemsSource = new Choice[]
        {
            new(TaskbarAppearance.Default, L.T("Windows default")), new(TaskbarAppearance.Transparent, L.T("Transparent")),
            new(TaskbarAppearance.Acrylic, L.T("Acrylic")), new(TaskbarAppearance.Blur, L.T("Blur")), new(TaskbarAppearance.Opaque, L.T("Opaque")),
        };
        CbLanguage.ItemsSource = new[] { new Choice("", L.T("Same as Windows")) }
            .Concat(L.Available.Select(l => new Choice(l.Code, l.Name))).ToArray();
        CbChannel.ItemsSource = new Choice[]
        {
            new(UpdateChannel.Auto, Updater.BuildChannel switch
            {
                UpdateChannel.LatestBuild => L.T("Automatic (new builds until the next release)"),
                UpdateChannel.Preview => L.T("Automatic (releases and previews)"),
                _ => L.T("Automatic (releases only)"),
            }),
            new(UpdateChannel.Stable, ChannelLabel(UpdateChannel.Stable)),
            new(UpdateChannel.Preview, ChannelLabel(UpdateChannel.Preview)),
            new(UpdateChannel.LatestBuild, ChannelLabel(UpdateChannel.LatestBuild)),
        };
        CbWheel.ItemsSource = new Choice[]
        {
            new(WheelVolumeMode.Off, L.T("Off")), new(WheelVolumeMode.Taskbar, L.T("Anywhere on the taskbar")),
            new(WheelVolumeMode.TrayArea, L.T("Over the clock and tray icons")),
        };

        // Windows is the source of truth for the Explorer page: show what it uses right now. Done before the
        // snapshots below, so this is not an edit (no undo step, no save, nothing applied). Skipped while an
        // earlier window's last change is still being applied (it would read the old value); the next
        // activation reads it then.
        if (!s_applying)
        {
            CaptureWindowsState(_settings);
            SetInWindows(_settings.Explorer);
        }
        _settings.Normalize();

        VersionText.Text = L.F("Version {0}", AppVersion());
        Updater.StateChanged += OnUpdaterStateChanged;
        RefreshUpdateUi();

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => Commit();

        // Any edit anywhere in the window restarts the save timer; Commit() compares against the last saved
        // state, so events that change nothing (navigation, search typing) cost one cheap serialization.
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => ScheduleSave()));
        // Voice Access and other accessibility tools flip a switch without a click.
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Switch_Toggled));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(Switch_Toggled));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => ScheduleSave()));
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => ScheduleSave()));
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ScheduleSave()));
        PreviewKeyDown += Window_PreviewKeyDown;
        KeyDown += Window_KeyDown;
        Activated += (_, _) => { EnsureKeyboardFocus(); RecaptureWindowsState(); };
        // handledEventsToo: buttons and toggles mark their mouse-up handled.
        AddHandler(MouseUpEvent, new MouseButtonEventHandler(Window_MouseUp), handledEventsToo: true);
        foreach (var pg in _pages.Append(PageSearch))
            if (pg is ScrollViewer sv) sv.PreviewMouseWheel += Page_PreviewMouseWheel;

        ApplyTheme();
        Rebind();
        _openSnapshot = _lastSaved = Snap();
        UpdateUndoState();

        _placement = SettingsWindowState.Load();
        int page = _placement?.Page ?? 0;
        Nav.SelectedIndex = page >= 0 && page < _pages.Length ? page : 0;
        ShowPage(Nav.SelectedIndex);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        TaskbarStyler.StatusChanged += OnTaskbarStyleStatusChanged;
        _settings.Saved += OnLiveSettingsSaved;
        _ready = true;
    }

    private static string AppVersion() => Updater.CurrentVersion;

    private string Snap() => JsonSerializer.Serialize(_settings, AppSettings.JsonOptions);

    /// <summary>Re-reads every binding and rebuilds the code-built parts after settings were changed from code.</summary>
    private void Rebind()
    {
        _suppress = true;
        try
        {
            DataContext = null;
            DataContext = _settings;
            BuildRightColumn();
            BuildCustomFolders();
            UpdateDependents();
            foreach (var (box, swatch) in ColorBoxes) ShowColor(box, swatch);
            BuildPreview();
        }
        finally { _suppress = false; }
    }

    // ---------- changes made outside this window ----------

    /// <summary>
    /// The live settings were saved (any thread). Usually by this window (then nothing differs from the last
    /// saved state by the time this runs), but also by the app: pins and folders changed from the Start menu. Show those values without an undo step.
    /// Background priority: after pending input, so never between a click's button-down and button-up.
    /// </summary>
    private void OnLiveSettingsSaved(object? sender, EventArgs e)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, RefreshFromOutside);
    }

    private void RefreshFromOutside()
    {
        try
        {
            if (_closed || !_ready || _busy) return; // busy: the running restore/reset rebinds everything when done
            var now = Snap();
            if (now == _lastSaved) return;
            RefreshControls();
            // With an edit of the user's still waiting for the save timer (or invalid), the next save records it
            // with an undo step as usual. Otherwise the outside change becomes part of the saved state, and the
            // undo history and "Revert all" keep it, so they don't silently undo what was changed elsewhere.
            if (_saveTimer.IsEnabled || _problem != null) return;
            CarryOutsideChange(_lastSaved, now);
            _lastSaved = now;
            UpdateUndoState();
        }
        catch (Exception ex) { Log.Warn("Showing settings changed outside the window failed: " + ex.Message); }
    }

    /// <summary>Copies every setting that differs between two saved states into the undo history and the open snapshot.</summary>
    private void CarryOutsideChange(string before, string after)
    {
        if (JsonNode.Parse(before) is not JsonObject a || JsonNode.Parse(after) is not JsonObject b) return;
        var changed = new List<(string Section, string Name, string Json)>();
        foreach (var (section, node) in b)
        {
            if (node is not JsonObject sb || a[section] is not JsonObject sa) continue;
            foreach (var (name, value) in sb)
            {
                string json = value?.ToJsonString() ?? "null";
                if ((sa[name]?.ToJsonString() ?? "null") != json) changed.Add((section, name, json));
            }
        }
        if (changed.Count == 0) return;
        string Patch(string state, bool pins)
        {
            try
            {
                if (JsonNode.Parse(state) is not JsonObject o) return state;
                foreach (var (section, name, json) in changed)
                    if ((pins || name != nameof(StartMenuSettings.PinnedItems)) && o[section] is JsonObject so) so[name] = JsonNode.Parse(json);
                // Through AppSettings, so the text matches Snap() exactly (states are compared as text).
                var settings = o.Deserialize<AppSettings>(AppSettings.JsonOptions)?.Normalize();
                return settings == null ? state : JsonSerializer.Serialize(settings, AppSettings.JsonOptions);
            }
            catch { return state; }
        }
        // Pins as they were before an import stay in the states from before it: undoing the import needs them.
        int lastImport = _history.FindLastIndex(h => h.Pins);
        for (int i = 0; i < _history.Count; i++) _history[i] = (Patch(_history[i].State, pins: i > lastImport), _history[i].Pins);
        _openSnapshot = Patch(_openSnapshot, pins: !_pinsImported);
    }

    // ---------- Windows state of the Explorer page ----------

    /// <summary>Reads what Windows uses now for the Explorer page's switches into <paramref name="target"/>.</summary>
    private static bool CaptureWindowsState(AppSettings target)
    {
        try { TweakEngine.CaptureCurrentState(target); return true; }
        catch (Exception ex) { Log.Warn("Reading the current Windows values failed: " + ex.Message); return false; }
    }

    /// <summary>Remembers what Windows has now, so a later change writes only what differs from it.</summary>
    private static void SetInWindows(ExplorerSettings values)
    {
        s_inWindows = new ExplorerSettings();
        CopyProps(s_inWindows, values);
        s_failedTweaks.Clear();
    }

    /// <summary>
    /// When the window is activated again (for example after using Folder Options or another tool), show what
    /// Windows uses now, so a later save never writes back a value that was changed elsewhere meanwhile.
    /// Not an edit: no undo step and nothing applied. Skipped while an edit of the user's is waiting or being
    /// applied (it would read the old value and hide that edit).
    /// </summary>
    private void RecaptureWindowsState()
    {
        try
        {
            if (!_ready || _closed || _busy || s_applying || _saveTimer.IsEnabled || _problem != null) return;
            if (Snap() != _lastSaved) return;
            var scratch = CloneSettings();
            if (scratch == null || !CaptureWindowsState(scratch)) return;
            AdoptWindowsState(scratch.Explorer, save: false);
        }
        catch (Exception ex) { Log.Warn("Refreshing the Windows values failed: " + ex.Message); }
    }

    /// <summary>
    /// Shows values read back from Windows (after opening, a reset or a restore) without making them an edit:
    /// they are carried into the undo history and "Revert all" (so undo never writes the old values back), and
    /// nothing is applied. With an unsaved edit waiting, the next save simply includes them.
    /// </summary>
    private void AdoptWindowsState(ExplorerSettings fromWindows, bool save)
    {
        SetInWindows(fromWindows);
        bool pending = Snap() != _lastSaved;
        CopyProps(_settings.Explorer, fromWindows);
        var now = Snap();
        if (!pending && now == _lastSaved) return;
        RefreshControls();
        if (pending) { ScheduleSave(); return; }
        CarryOutsideChange(_lastSaved, now);
        _lastSaved = now;
        if (save)
        {
            try { _settings.Save(); }
            catch (Exception ex) { Log.Error("Saving settings read back from Windows failed", ex); }
        }
        UpdateUndoState();
    }

    /// <summary>
    /// Re-reads bound values into the existing controls (nothing is rebuilt under the mouse). Skips a drop-down
    /// that is open and a text box being typed in. Raises no save: _suppress is set.
    /// </summary>
    private void RefreshControls()
    {
        _suppress = true;
        try
        {
            foreach (var fe in Descendants<FrameworkElement>(this))
            {
                if (fe is ComboBox { IsDropDownOpen: true }) continue;
                if (fe is TextBoxBase && fe.IsKeyboardFocusWithin) continue;
                var props = new List<DependencyProperty>();
                var en = fe.GetLocalValueEnumerator();
                while (en.MoveNext()) props.Add(en.Current.Property);
                foreach (var dp in props)
                    BindingOperations.GetBindingExpressionBase(fe, dp)?.UpdateTarget();
            }
            // Code-built right column: update the drop-downs in place.
            int i = 0;
            foreach (var child in RightColumnList.Children)
            {
                if (i >= RightItems.Length) break;
                string id = RightItems[i++].Id;
                if (child is SettingRow { Content: ComboBox { IsDropDownOpen: false } cb })
                {
                    var mode = ShownMode(id);
                    if (!Equals(cb.SelectedValue, mode)) cb.SelectedValue = mode;
                }
            }
            // Folders added from the Start menu: rebuild the list unless the pointer or focus is in it.
            if (FoldersKey() != _foldersKey)
            {
                if (CustomFolderList.IsMouseOver || CustomFolderList.IsKeyboardFocusWithin) _foldersStale = true;
                else BuildCustomFolders();
            }
            UpdateDependents();
            foreach (var (box, swatch) in ColorBoxes) ShowColor(box, swatch);
            BuildPreview();
        }
        finally { _suppress = false; }
    }

    private string _foldersKey = "";
    private bool _foldersStale;

    private string FoldersKey() =>
        string.Join("\n", _settings.StartMenu.CustomFolders.Select(f => $"{f.Path}|{f.Name}|{f.Mode}"));

    private void CustomFolderList_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_foldersStale || _closed || CustomFolderList.IsKeyboardFocusWithin) return;
        _foldersStale = false;
        bool s = _suppress;
        _suppress = true;
        try { BuildCustomFolders(); BuildPreview(); }
        finally { _suppress = s; }
    }

    // ---------- theme ----------

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle
            or UserPreferenceCategory.Accessibility) // contrast themes
            Dispatcher.BeginInvoke(() => { if (!_closed) { ApplyTheme(); BuildPreview(); } });
    }

    private static bool IsDarkTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private Color AccentColor()
    {
        var a = SystemParameters.WindowGlassColor;
        return Color.FromRgb(a.R, a.G, a.B);
    }

    /// <summary>The accent, lightened (dark theme) or darkened (light theme) until small text reaches 4.5:1 contrast.</summary>
    private static Color ReadableAccent(Color accent, bool dark)
    {
        // Roughly what cards look like: #0DFFFFFF over #202020 in dark, #F3F3F3 page background in light.
        var bg = dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        var toward = dark ? Colors.White : Colors.Black;
        var c = accent;
        for (int i = 0; i < 30 && MenuTheme.Contrast(c, bg) < 4.5; i++) c = Blend(c, toward, 0.1);
        return c;
    }

    private void ApplyTheme()
    {
        try
        {
            bool contrast = SystemParameters.HighContrast;
            bool dark = contrast
                ? MenuTheme.Contrast(SystemColors.WindowColor, Colors.White) > MenuTheme.Contrast(SystemColors.WindowColor, Colors.Black)
                : IsDarkTheme();
            Resources["OnAccentBrush"] = contrast ? Brush(SystemColors.HighlightTextColor) : Brushes.White;
            Resources["NavSelLineBrush"] = contrast ? Brush(SystemColors.HighlightColor) : Brushes.Transparent;
            Resources["AccentBrush"] = Brush(contrast ? SystemColors.HighlightColor : AccentColor());
            // Accent used for text and thin outlines (restart badges, Reset page links): the raw accent is often
            // too dark on the dark background (and can be too light on the light one).
            Resources["AccentTextBrush"] = Brush(contrast ? SystemColors.HotTrackColor : ReadableAccent(AccentColor(), dark));
            if (contrast)
            {
                // Windows' contrast themes: only the colours the user chose there, solid (no Mica), and lines
                // instead of shades.
                var back = Brush(SystemColors.WindowColor);
                var text = Brush(SystemColors.WindowTextColor);
                foreach (var key in new[] { "BgBrush", "CardBrush", "NavSelBrush", "HoverBrush", "ControlBgBrush", "InfoBarBrush", "PopupBgBrush", "BarBrush" })
                    Resources[key] = back;
                foreach (var key in new[] { "TextBrush", "SubtleBrush", "CardBorderBrush", "ControlBorderBrush", "SwitchBorderBrush" })
                    Resources[key] = text;
            }
            else if (dark)
            {
                Resources["BgBrush"] = _mica ? Brushes.Transparent : Brush("#202020");
                Resources["CardBrush"] = Brush("#0DFFFFFF");
                Resources["CardBorderBrush"] = Brush("#19FFFFFF");
                Resources["TextBrush"] = Brush("#FFFFFF");
                Resources["SubtleBrush"] = Brush("#C8C8C8");
                Resources["NavSelBrush"] = Brush("#1FFFFFFF");
                Resources["HoverBrush"] = Brush("#14FFFFFF");
                Resources["ControlBgBrush"] = Brush("#3A3A3A");
                Resources["ControlBorderBrush"] = Brush("#555555");
                Resources["SwitchBorderBrush"] = Brush("#9A9A9A");
                Resources["InfoBarBrush"] = Brush("#433519");
                Resources["PopupBgBrush"] = Brush("#2C2C2C");
                Resources["BarBrush"] = Brush("#40000000");
            }
            else
            {
                Resources["BgBrush"] = _mica ? Brushes.Transparent : Brush("#F3F3F3");
                Resources["CardBrush"] = Brush("#B3FFFFFF");
                Resources["CardBorderBrush"] = Brush("#14000000");
                Resources["TextBrush"] = Brush("#1A1A1A");
                Resources["SubtleBrush"] = Brush("#5F5F5F");
                Resources["NavSelBrush"] = Brush("#0D000000");
                Resources["HoverBrush"] = Brush("#08000000");
                Resources["ControlBgBrush"] = Brush("#FFFFFF");
                Resources["ControlBorderBrush"] = Brush("#CCCCCC");
                Resources["SwitchBorderBrush"] = Brush("#666666");
                Resources["InfoBarBrush"] = Brush("#FFF4CE");
                Resources["PopupBgBrush"] = Brush("#FFFFFF");
                Resources["BarBrush"] = Brush("#80FFFFFF");
            }

            if (_hwnd != IntPtr.Zero)
            {
                int useDark = dark ? 1 : 0;
                SettingsDwm.DwmSetWindowAttribute(_hwnd, 20, ref useDark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
        }
        catch (Exception ex) { Log.Error("ApplyTheme failed", ex); }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Restore the last size/position (skipped if that spot is no longer on any monitor).
            bool placed = _placement?.TryApply(_hwnd) == true;
            if (placed && _placement!.Maximized) WindowState = WindowState.Maximized;
            // On a small or strongly scaled screen the window can be taller than the room there is. Centred, that
            // put its title bar above the top edge the first time.
            if (SettingsWindowState.WorkArea(_hwnd) is { } work)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                MinWidth = Math.Min(MinWidth, (work.Right - work.Left) / dpi.DpiScaleX);
                MinHeight = Math.Min(MinHeight, (work.Bottom - work.Top) / dpi.DpiScaleY);
            }
            // Also after restoring: the resolution or scaling may have changed since.
            if (WindowState != WindowState.Maximized) SettingsWindowState.FitToScreen(_hwnd);
        }
        catch (Exception ex) { Log.Warn("Restoring window placement failed: " + ex.Message); }
        try
        {
            int backdrop = 2; // Mica
            int hr = SettingsDwm.DwmSetWindowAttribute(_hwnd, 38, ref backdrop, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE
            if (hr == 0)
            {
                var src = HwndSource.FromHwnd(_hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new SettingsDwm.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                SettingsDwm.DwmExtendFrameIntoClientArea(_hwnd, ref m);
                _mica = true;
            }
        }
        catch (Exception ex) { Log.Warn("Mica unavailable: " + ex.Message); }
        ApplyTheme();
    }

    // ---------- navigation ----------

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages.Length == 0 || !ReferenceEquals(e.OriginalSource, Nav)) return;
        if (SearchBox.Text.Length > 0) SearchBox.Text = ""; // leaving search: show the picked page
        ClearHighlight();
        ShowPage(Nav.SelectedIndex);
    }

    public void GoToPage(int index)
    {
        if (index < 0 || index >= _pages.Length) return;
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
        if (Nav.SelectedIndex != index) Nav.SelectedIndex = index;
        else ShowPage(index);
    }

    private void ShowPage(int index)
    {
        bool searching = SearchBox.Text.Trim().Length > 0;
        PageSearch.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        for (int p = 0; p < _pages.Length; p++)
            _pages[p].Visibility = !searching && p == index ? Visibility.Visible : Visibility.Collapsed;
        EnsureKeyboardFocus(); // focus may have been on the page just hidden
        if (searching) return;
        if (index == StartPage) BuildPreview();
        if (index == AboutPage && string.IsNullOrEmpty(WindowsText.Text))
        {
            try { WindowsText.Text = SystemInfo.Describe(translate: true); } catch { WindowsText.Text = Environment.OSVersion.ToString(); }
        }
    }

    // ---------- mouse wheel ----------

    /// <summary>
    /// Scrolls a page by the standard amount per wheel notch, whatever is under the pointer. Without this, every
    /// notch that lands on a control in a row goes to that control first: a focused drop-down changes its value
    /// (and marks the wheel handled), the tint text box's own scroller swallows it, so the page barely moves.
    /// Proportional to the delta, so high-resolution wheels and touchpads (less than 120 per event) scroll smoothly
    /// instead of a full step per event. An open drop-down list (in its own popup, with mouse capture) keeps the wheel.
    /// </summary>
    private void Page_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv || e.Delta == 0) return;
        if (Mouse.Captured != null) return; // an open drop-down, a dragged slider or scroll bar thumb
        if (e.OriginalSource is Visual v && !ReferenceEquals(PresentationSource.FromVisual(v), PresentationSource.FromVisual(this)))
            return; // over a popup (drop-down list), not the page
        if (sv.ScrollableHeight <= 0) { e.Handled = true; return; }
        int lines = SystemParameters.WheelScrollLines;
        double perNotch = lines < 0 ? Math.Max(16, sv.ViewportHeight - 16) // "one screen at a time"
            : Math.Max(1, lines) * 16.0;                                    // WPF's line height: 48 px for 3 lines
        // ScrollToVerticalOffset takes effect at the next layout pass: notches arriving before it (a fast spin)
        // continue from the offset already asked for instead of the stale current one.
        long now = Environment.TickCount64;
        double from = ReferenceEquals(_wheelViewer, sv) && now - _wheelTick < 250 ? _wheelTarget : sv.VerticalOffset;
        _wheelTarget = Math.Clamp(from - e.Delta / 120.0 * perNotch, 0, sv.ScrollableHeight);
        _wheelViewer = sv;
        _wheelTick = now;
        sv.ScrollToVerticalOffset(_wheelTarget);
        e.Handled = true;
    }

    private ScrollViewer? _wheelViewer;
    private double _wheelTarget;
    private long _wheelTick;

    // ---------- search ----------

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_pages.Length == 0) return;
        if (SearchBox.Text.Trim().Length > 0) BuildSearchResults(SearchBox.Text.Trim());
        else SearchResults.Children.Clear(); // or Enter in the empty box would open the first result of the last search
        ShowPage(Nav.SelectedIndex);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
        else if ((e.Key == Key.Enter || e.Key == Key.Down) && SearchResults.Children.Count > 0
                 && SearchResults.Children[0] is Button first)
        {
            if (e.Key == Key.Enter) first.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, first));
            else first.Focus();
            e.Handled = true;
        }
    }

    private IEnumerable<(int Page, SettingRow Row)> AllRows()
    {
        for (int p = 0; p < _pages.Length; p++)
            foreach (var row in Descendants<SettingRow>(_pages[p]))
                yield return (p, row);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject d) continue;
            if (d is T t) yield return t;
            foreach (var x in Descendants<T>(d)) yield return x;
        }
    }

    private void BuildSearchResults(string query)
    {
        SearchResults.Children.Clear();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int count = 0;
        foreach (var (page, row) in AllRows())
        {
            string hay = $"{row.Title} {row.Description} {PageNames[page]}";
            if (!words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase)) || IsHiddenOn(_pages[page], row)) continue;
            if (++count > 60) break;
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = row.Title, FontSize = 14 });
            var sub = new TextBlock { Text = PageNames[page], FontSize = 12 };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
            content.Children.Add(sub);
            var b = new Button { Content = content, Style = (Style)FindResource("ResultButton") };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{row.Title}, {PageNames[page]}");
            var target = row; int targetPage = page;
            b.Click += (_, _) => JumpTo(targetPage, target);
            SearchResults.Children.Add(b);
        }
        SearchTitle.Text = count == 0 ? L.F("No settings match \"{0}\"", query) : L.T("Search results");
    }

    /// <summary>Its part of the page is not shown now (colors of your own while others are picked).</summary>
    private static bool IsHiddenOn(DependencyObject page, DependencyObject row)
    {
        for (DependencyObject? d = row; d != null && d != page; d = LogicalTreeHelper.GetParent(d))
            if (d is UIElement { Visibility: not Visibility.Visible }) return true;
        return false;
    }

    private void JumpTo(int page, SettingRow row)
    {
        // The rows built in code (right column items, your own folders) are made anew by Undo, a reset or a change
        // from the Start menu; a result listed before that still points at the old row, which is no longer on the page.
        if (!AllRows().Any(r => ReferenceEquals(r.Row, row)))
        {
            var again = AllRows().FirstOrDefault(r => r.Page == page && r.Row.Title == row.Title && r.Row.Description == row.Description).Row;
            if (again != null) row = again;
        }
        GoToPage(page);
        ClearHighlight();
        row.IsHighlighted = true;
        _highlighted = row;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            try
            {
                row.BringIntoView();
                if (row.Content is Control c && c.Focusable && c.IsEnabled) c.Focus();
            }
            catch (Exception ex) { Log.Warn("Jump to setting failed: " + ex.Message); }
        });
    }

    private void ClearHighlight()
    {
        if (_highlighted != null) _highlighted.IsHighlighted = false;
        _highlighted = null;
    }

    // ---------- keyboard ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _busy) return;
        if (e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        int n = e.Key switch
        {
            >= Key.D1 and <= Key.D6 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad6 => e.Key - Key.NumPad1,
            _ => -1,
        };
        if (n >= 0)
        {
            GoToPage(n);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && !(Keyboard.FocusedElement is TextBoxBase tb && tb.CanUndo))
        {
            // A text box with its own typing to undo keeps Ctrl+Z; everywhere else it undoes the last setting change.
            Undo();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Keyboard shortcuts (Ctrl+Z, Ctrl+F, Ctrl+1..6, Esc) only reach the window while something in it has
    /// keyboard focus. Nothing does when the window opens, after a button is pressed through UI Automation
    /// (which doesn't focus it), or after the focused element was hidden (page switch) or disabled (Undo with
    /// nothing left, a busy restore). Put focus on the selected page in the navigation list then.
    /// </summary>
    /// <remarks>
    /// Never during a click: the click that activates the window arrives right after Activated, and moving focus
    /// between its button-down and button-up (or before a drop-down it opened has taken focus) closes that
    /// drop-down or loses the click. So this runs at Background priority (after pending input), and while a mouse
    /// button is down or the mouse is captured it waits for the button to be released.
    /// </remarks>
    private void EnsureKeyboardFocus()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            try
            {
                if (_closed || !IsActive) return;
                if (MouseBusy())
                {
                    _focusAfterClick = true; // see Window_PreviewMouseUp
                    return;
                }
                var f = Keyboard.FocusedElement;
                bool lost = f == null || ReferenceEquals(f, this)
                    || f is UIElement u && (!u.IsVisible || !u.IsEnabled);
                if (!lost) return;
                if (Nav.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, Nav.SelectedIndex)) is ListBoxItem item && item.Focus()) return;
                Nav.Focus();
            }
            catch (Exception ex) { Log.Warn("Restoring keyboard focus failed: " + ex.Message); }
        });
    }

    private bool _focusAfterClick;

    private static bool MouseBusy() =>
        Mouse.Captured != null || Mouse.LeftButton == MouseButtonState.Pressed
        || Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed;

    private void Window_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_focusAfterClick) return;
        _focusAfterClick = false;
        EnsureKeyboardFocus(); // only acts if the click itself left nothing focused
    }

    // Bubbling: an open ComboBox or the search box handles Esc first.
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            e.Handled = true;
            Close();
        }
    }

    // ---------- enabled states ----------

    private void UpdateDependents()
    {
        try
        {
            var sm = _settings.StartMenu; var tb = _settings.Taskbar;
            StartBody.IsEnabled = sm.Enabled;
            StartOffNote.Visibility = sm.Enabled ? Visibility.Collapsed : Visibility.Visible;
            RowRecentCount.IsEnabled = sm.ShowRecentPrograms;
            RowNewPrograms.IsEnabled = sm.ShowAllPrograms;
            RowFoldersFirst.IsEnabled = sm.ShowAllPrograms;
            CustomColors.Visibility = sm.Skin == MenuSkin.Custom ? Visibility.Visible : Visibility.Collapsed;
            RowTheme.IsEnabled = RowAccent.IsEnabled = sm.Skin == MenuSkin.Modern;
            RowTranslucent.IsEnabled = sm.Skin != MenuSkin.Classic;
            RowPowerAction.IsEnabled = sm.ShowPowerButton;
            RowMiddleMute.IsEnabled = tb.WheelVolume != WheelVolumeMode.Off;
            RowTint.IsEnabled = tb.Appearance != TaskbarAppearance.Default;
            var ex = _settings.Explorer;
            RowAltTab.IsEnabled = SystemInfo.HasClassicAltTab || ex.ClassicAltTab == true; // off is always possible
            AltTabNote.Visibility = SystemInfo.HasClassicAltTab ? Visibility.Collapsed : Visibility.Visible;
            RowClassicMenuRepair.Visibility = ex.ClassicContextMenu == true && TweakEngine.ClassicMenuIncomplete() ? Visibility.Visible : Visibility.Collapsed;
            UpdateAppearanceStatus();
            // Only when a restart would change something: "Same as Windows" can mean the language already in use.
            BtnRestartEzShell.Visibility = L.Pick(_settings.General.Language, CultureInfo.CurrentUICulture) != L.Current
                ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception e) { Log.Error("UpdateDependents failed", e); }
    }

    /// <summary>
    /// Under "Taskbar style": what actually happened when the style was applied (TaskbarStyler.StatusText),
    /// or, before one is chosen, a heads-up when this Windows build would hide it anyway.
    /// </summary>
    private void UpdateAppearanceStatus()
    {
        var tb = _settings.Taskbar;
        string? text = tb.Appearance == TaskbarAppearance.Default
            ? TaskbarStyler.ProbeUnsupported()
            : TaskbarStyler.StatusText ?? TaskbarStyler.ProbeUnsupported();
        // Only news: this runs after every edit, on every page.
        if (_ready && text != null && text != AppearanceStatus.Text && PageTaskbar.IsVisible)
            ScreenReader.Say(this, text, "TaskbarStyle");
        AppearanceStatus.Text = text ?? "";
        AppearanceStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnTaskbarStyleStatusChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnTaskbarStyleStatusChanged)); return; }
        try { UpdateAppearanceStatus(); } catch (Exception ex) { Log.Error("Updating the taskbar style status failed", ex); }
    }

    // ---------- right column ----------

    private RightItemMode ShownMode(string id)
    {
        var mode = _settings.StartMenu.RightColumn.TryGetValue(id, out var m) ? m : RightItemMode.Hidden;
        return mode == RightItemMode.Menu && !CanBeMenu(id) ? RightItemMode.Link : mode;
    }

    private static bool CanBeMenu(string id) => RightColumnItems.All.Any(d => d.Id == id && d.SupportsMenu);

    private void BuildRightColumn()
    {
        RightColumnList.Children.Clear();
        foreach (var (id, label) in RightItems)
        {
            var cb = new ComboBox
            {
                MinWidth = 130, ItemsSource = CanBeMenu(id) ? ItemModes : ItemModesWithoutMenu,
                SelectedValuePath = "Value", DisplayMemberPath = "Label", SelectedValue = ShownMode(id),
            };
            string key = id;
            cb.SelectionChanged += (_, _) =>
            {
                if (cb.SelectedValue is RightItemMode chosen) _settings.StartMenu.RightColumn[key] = chosen;
            };
            RightColumnList.Children.Add(new SettingRow { Title = label, Content = cb });
        }
    }

    // ---------- custom folders ----------

    private void BuildCustomFolders()
    {
        _foldersKey = FoldersKey();
        _foldersStale = false;
        CustomFolderList.Children.Clear();
        var list = _settings.StartMenu.CustomFolders;
        for (int i = 0; i < list.Count; i++)
        {
            var folder = list[i];
            int index = i;
            string title = string.IsNullOrWhiteSpace(folder.Name) ? folder.Path : folder.Name!;
            var cb = new ComboBox
            {
                MinWidth = 100, ItemsSource = ItemModes, SelectedValuePath = "Value", DisplayMemberPath = "Label",
                SelectedValue = folder.Mode, Margin = new Thickness(0, 0, 8, 0),
            };
            System.Windows.Automation.AutomationProperties.SetName(cb, title);
            cb.SelectionChanged += (_, _) => { if (cb.SelectedValue is RightItemMode m) folder.Mode = m; };
            Button Small(string glyph, string tip, bool enabled, Action act)
            {
                var b = new Button
                {
                    Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), TextWrapping = TextWrapping.NoWrap },
                    ToolTip = tip, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2, 0, 0, 0), IsEnabled = enabled,
                };
                System.Windows.Automation.AutomationProperties.SetName(b, $"{tip}: {title}");
                b.Click += (_, _) =>
                {
                    try { act(); } catch (Exception ex) { Log.Error("Folder edit failed", ex); }
                    // Rebuild after this click finishes routing (the button is removed by the rebuild).
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_closed) return;
                        BuildCustomFolders();
                        BuildPreview();
                        int now = list.IndexOf(folder);
                        FocusFolderButton(now >= 0 ? now : index, tip);
                    });
                    ScheduleSave();
                };
                return b;
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(cb);
            // Look the folder up at click time: the open Start menu can change this list meanwhile.
            buttons.Children.Add(Small("", L.T("Move up"), index > 0, () =>
                { int i = list.IndexOf(folder); if (i > 0) { list.RemoveAt(i); list.Insert(i - 1, folder); } }));
            buttons.Children.Add(Small("", L.T("Move down"), index < list.Count - 1, () =>
                { int i = list.IndexOf(folder); if (i >= 0 && i < list.Count - 1) { list.RemoveAt(i); list.Insert(i + 1, folder); } }));
            buttons.Children.Add(Small("", L.T("Remove"), true, () => list.Remove(folder)));
            CustomFolderList.Children.Add(new SettingRow
            {
                Title = title, Description = string.IsNullOrWhiteSpace(folder.Name) ? "" : folder.Path, Content = buttons,
            });
        }
    }

    /// <summary>
    /// After the list was rebuilt: focus the same button of the same folder again, so pressing Move up twice works.
    /// At the end of the list that button is off, and after Remove the folder is gone; then the nearest one.
    /// </summary>
    private void FocusFolderButton(int index, string tip)
    {
        index = Math.Min(index, CustomFolderList.Children.Count - 1);
        if (index < 0) { BtnAddFolder.Focus(); return; }
        if (CustomFolderList.Children[index] is not SettingRow { Content: Panel panel }) return;
        CustomFolderList.UpdateLayout(); // the new rows can't take the focus before that
        var buttons = panel.Children.OfType<Button>().Where(b => b.IsEnabled).ToList();
        (buttons.FirstOrDefault(b => Equals(b.ToolTip, tip)) ?? buttons.FirstOrDefault())?.Focus();
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = L.T("Add a folder to the Start menu") };
            if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;
            var path = dlg.FolderName.TrimEnd('\\');
            if (path.Length == 2 && path[1] == ':') path += "\\"; // keep drive roots valid
            var list = _settings.StartMenu.CustomFolders;
            if (list.Any(f => string.Equals(f.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                return;
            list.Add(new CustomFolder { Path = path, Name = System.IO.Path.GetFileName(path.TrimEnd('\\')), Mode = RightItemMode.Menu });
            BuildCustomFolders();
            BuildPreview();
            ScheduleSave();
        }
        catch (Exception ex) { Log.Error("Add folder failed", ex); }
    }

    // ---------- Start menu preview ----------

    /// <summary>A small static drawing of the classic menu reflecting the current Start menu options.</summary>
    private void BuildPreview()
    {
        try
        {
            if (PageStart.Visibility != Visibility.Visible && PreviewHost.Child != null) return; // refreshed when shown
            var sm = _settings.StartMenu;
            double k = sm.Size switch { MenuSize.Compact => 0.85, MenuSize.Large => 1.15, _ => 1.0 };
            // The menu's own colours, so the preview can't show something the menu doesn't do.
            var look = MenuTheme.Create(sm, translucent: false);
            var accent = look.HighContrast ? look.Accent : AccentColor();
            double font = 11 * k, icon = (sm.LargeIcons ? 18 : 12) * k;

            TextBlock Txt(string s, System.Windows.Media.Brush fg, double size, bool bold = false) => new()
            {
                Text = s, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            var colors = look; // of the column being drawn
            UIElement Item(string s, bool withIcon = true)
            {
                // A DockPanel, so a name that is still too long is trimmed with "…" rather than cut.
                var row = new DockPanel { Margin = new Thickness(0, 2 * k, 0, 2 * k) };
                if (withIcon)
                    row.Children.Add(new Border
                    {
                        Width = icon, Height = icon, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 6 * k, 0),
                        Background = Brush(Color.FromArgb(0xC0, accent.R, accent.G, accent.B)),
                    });
                row.Children.Add(Txt(s, colors.Foreground, font));
                return row;
            }
            Border Separator() => new() { Height = 1, Background = colors.Separator, Margin = new Thickness(0, 4 * k, 0, 4 * k) };

            // Left column
            var left = new DockPanel { LastChildFill = false, Margin = new Thickness(8 * k) };
            if (sm.ShowSearchBox)
            {
                var search = new Border
                {
                    BorderBrush = look.SearchBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                    Background = look.SearchBackground, Padding = new Thickness(6 * k, 3 * k, 6 * k, 3 * k),
                    Child = Txt(StartMenuWindow.SearchHint(sm), look.SecondaryForeground, font), Margin = new Thickness(0, 4 * k, 0, 0),
                };
                DockPanel.SetDock(search, Dock.Bottom);
                left.Children.Add(search);
            }
            if (sm.ShowAllPrograms)
            {
                var all = new StackPanel();
                all.Children.Add(Separator());
                all.Children.Add(Txt(L.T("All Programs") + "  ▸", look.Foreground, font, bold: true));
                DockPanel.SetDock(all, Dock.Bottom);
                left.Children.Add(all);
            }
            var list = new StackPanel();
            if (sm.ShowPinned)
                foreach (var s in new[] { L.T("Web browser"), L.T("Mail"), L.T("File Explorer") }) list.Children.Add(Item(s));
            int recent = sm.ShowRecentPrograms ? Math.Min(sm.RecentProgramsCount, sm.Size == MenuSize.Large ? 4 : 5) : 0;
            if (sm.ShowPinned && recent > 0) list.Children.Add(Separator());
            var names = new[] { L.T("Notepad"), L.T("Calculator"), "Paint", L.T("Photos"), "Terminal" };
            for (int i = 0; i < recent; i++) list.Children.Add(Item(names[i]));
            if (list.Children.Count > 0)
            {
                // One selected item, which is where the accent colour goes.
                var first = list.Children[0];
                list.Children.RemoveAt(0);
                if (first is Panel { Children: [.., TextBlock label] } && look.HoverForeground is { } on) label.Foreground = on;
                list.Children.Insert(0, new Border
                {
                    Background = look.Hover, BorderBrush = look.HoverOutline, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3), Margin = new Thickness(-4, 0, -4, 0), Padding = new Thickness(3, 0, 3, 0), Child = first,
                });
            }
            else list.Children.Add(Txt(L.T("(empty)"), look.SecondaryForeground, font));
            DockPanel.SetDock(list, Dock.Top);
            left.Children.Add(list);

            // Right column
            colors = look.Right;
            var rightPanel = new DockPanel { LastChildFill = false, Margin = new Thickness(8 * k) };
            if (sm.ShowPowerButton)
            {
                string power = PowerChoices.FirstOrDefault(c => Equals(c.Value, sm.PowerButtonAction))?.Label ?? L.T("Shut down");
                var btn = new Border
                {
                    BorderBrush = colors.Separator, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                    Background = colors.PowerBackground,
                    Padding = new Thickness(8 * k, 3 * k, 8 * k, 3 * k), HorizontalAlignment = HorizontalAlignment.Right,
                    Child = Txt(power + "  ▸", colors.Foreground, font), Margin = new Thickness(0, 4 * k, 0, 0),
                };
                DockPanel.SetDock(btn, Dock.Bottom);
                rightPanel.Children.Add(btn);
            }
            var items = new StackPanel();
            if (sm.ShowUserHeader)
            {
                var user = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6 * k) };
                user.Children.Add(new Ellipse
                {
                    Width = 22 * k, Height = 22 * k, Margin = new Thickness(0, 0, 6 * k, 0),
                    Fill = Brush(Color.FromArgb(0xE0, accent.R, accent.G, accent.B)),
                });
                user.Children.Add(Txt(L.T("User"), colors.Foreground, font, bold: true));
                items.Children.Add(user);
            }
            int shown = 0, max = sm.Size == MenuSize.Large ? 7 : 9;
            foreach (var (id, label) in RightItems)
            {
                if (!sm.RightColumn.TryGetValue(id, out var mode) || mode == RightItemMode.Hidden) continue;
                if (shown++ >= max) break;
                items.Children.Add(Item(mode == RightItemMode.Menu ? label + "  ▸" : label, withIcon: false));
            }
            foreach (var f in sm.CustomFolders.Where(f => f.Mode != RightItemMode.Hidden))
            {
                if (shown++ >= max) break;
                items.Children.Add(Item(string.IsNullOrWhiteSpace(f.Name) ? System.IO.Path.GetFileName(f.Path.TrimEnd('\\')) : f.Name!, withIcon: false));
            }
            if (sm.ShowEzShellSettingsLink)
            {
                items.Children.Add(Separator());
                items.Children.Add(Item(L.T("EzShell settings"), withIcon: false));
            }
            DockPanel.SetDock(items, Dock.Top);
            rightPanel.Children.Add(items);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(177 * k) });
            // Wider for long names, such as "Devices and Printers" in French: the real menu shows them whole.
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 141 * k });
            rightPanel.MaxWidth = 220 * k;
            var rightBorder = new Border { Background = look.RightBackground, CornerRadius = look.SquareCorners ? new CornerRadius(0) : new CornerRadius(0, 7, 7, 0), Child = rightPanel };
            Grid.SetColumn(rightBorder, 1);
            grid.Children.Add(left);
            grid.Children.Add(rightBorder);

            PreviewHost.Child = new Border
            {
                Height = 330 * k, CornerRadius = new CornerRadius(look.SquareCorners ? 0 : 8), BorderThickness = new Thickness(1),
                BorderBrush = look.Separator, Background = look.LeftBackground, Opacity = sm.UseTranslucency && MenuTheme.AllowsTranslucency(sm) ? 0.93 : 1.0, Child = grid,
                ClipToBounds = true,
            };
        }
        catch (Exception ex) { Log.Error("Start menu preview failed", ex); }
    }

    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // ---------- colour boxes ----------

    private static bool IsValidColor(TextBox box) =>
        (BindingOperations.GetBinding(box, TextBox.TextProperty)?.ValidationRules[0] as ColorRule)?.IsValid(box.Text) == true;

    /// <summary>Leaving the box with a half-typed colour shows the one in use again (<see cref="ColorRule"/> kept it).</summary>
    private void ColorBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (IsValidColor(box)) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        ScreenReader.Say(this, L.F("That wasn't a complete color. It is still {0}.", box.Text), "Color");
    }

    private (TextBox Box, Border Swatch)[] ColorBoxes =>
    [
        (TintBox, TintSwatch), (CustomBackgroundBox, CustomBackgroundSwatch), (CustomTextBox, CustomTextSwatch), (CustomHighlightBox, CustomHighlightSwatch),
    ];

    private void ColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        foreach (var (box, swatch) in ColorBoxes)
            if (box == sender && swatch != null) ShowColor(box, swatch); // null while the window is being loaded
    }

    /// <summary>Shows the colour in the square next to the box; empty and red while it isn't complete.</summary>
    private void ShowColor(TextBox box, Border swatch)
    {
        bool valid = IsValidColor(box);
        if (box == TintBox) TintNote.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        if (!valid)
        {
            swatch.Background = Brushes.Transparent;
            swatch.BorderBrush = Brushes.Red;
            return;
        }
        swatch.ClearValue(Border.BorderBrushProperty);
        TaskbarStyler.ParseColor(box.Text, out byte a, out byte r, out byte g, out byte b);
        swatch.Background = Brush(Color.FromArgb(a, r, g, b));
    }

    /// <summary>Returns a user-facing problem with the settings, or null when they are safe to save and apply.</summary>
    private static string? Validate(AppSettings s)
    {
        if (s.General == null || s.StartMenu == null || s.Taskbar == null || s.Explorer == null)
            return L.T("A settings section is missing.");
        var sm = s.StartMenu; var tb = s.Taskbar;
        if (!Enum.IsDefined(sm.WinKeyOpens) || !Enum.IsDefined(sm.StartButtonOpens) || !Enum.IsDefined(sm.Theme)
            || !Enum.IsDefined(sm.PowerButtonAction) || !Enum.IsDefined(sm.Size) || !Enum.IsDefined(sm.Skin)
            || !Enum.IsDefined(tb.Appearance) || !Enum.IsDefined(tb.WheelVolume)
            || !Enum.IsDefined(s.General.UpdateChannel))
            return L.T("A setting has an unknown option value.");
        if (sm.RecentProgramsCount < 0 || sm.RecentProgramsCount > 30)
            return L.T("The number of recent programs must be between 0 and 30.");
        if (sm.CustomFolders == null || sm.CustomFolders.Any(f => f == null || string.IsNullOrWhiteSpace(f.Path) || !Enum.IsDefined(f.Mode)))
            return L.T("Every folder in the Start menu's right column needs a path.");
        if (sm.PinnedItems == null)
            return L.T("The pinned programs list is missing.");
        if (sm.RightColumn == null || sm.RightColumn.Values.Any(v => !Enum.IsDefined(v)))
            return L.T("The Start menu right column has invalid entries.");
        if (!StartMenuSettings.IsValidColor(sm.CustomBackgroundColor) || !StartMenuSettings.IsValidColor(sm.CustomTextColor)
            || !StartMenuSettings.IsValidColor(sm.CustomHighlightColor))
            return L.T("The Start menu colors must look like #RRGGBB.");
        if (!TaskbarSettings.IsValidTint(tb.TintColor))
            return L.T("The taskbar tint color must look like #AARRGGBB (or #RRGGBB).");
        return null;
    }

    // ---------- save + apply ----------

    private void Switch_Toggled(object sender, RoutedEventArgs e)
    {
        // Later: the setting behind the switch may not have the new value yet.
        if (_ready && !_suppress && !_closed) Dispatcher.BeginInvoke(ScheduleSave);
    }

    private void ScheduleSave()
    {
        if (!_ready || _suppress || _closed) return;
        UpdateDependents();
        if (PageStart.Visibility == Visibility.Visible) BuildPreview();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>
    /// Saves the settings if they changed since the last save and starts applying them. Returns false when
    /// they are invalid or couldn't be saved (the problem is shown in the info bar).
    /// </summary>
    private bool Commit(bool apply = true, bool pinsReplaced = false)
    {
        _saveTimer.Stop();
        if (_busy) { if (!_closed) _saveTimer.Start(); return false; } // a restore/restart is running: try again later
        try
        {
            UpdateDependents();
            var now = Snap();
            if (now == _lastSaved)
            {
                // The change that couldn't be saved was taken back by hand: nothing is waiting any more.
                if (_problem != null) { _problem = null; UpdateInfoBar(); }
                UpdateUndoState();
                return true;
            }
            var problem = Validate(_settings);
            if (problem != null)
            {
                _problem = L.F("Not saved yet: {0}", problem);
                UpdateInfoBar();
                SetStatus(L.T("Waiting for a valid value…"));
                return false;
            }
            try { _settings.Save(); }
            catch (Exception ex)
            {
                Log.Error("Saving settings failed", ex);
                _problem = L.F("Couldn't save settings: {0}", ex.Message);
                UpdateInfoBar();
                return false;
            }
            _problem = null;
            PushHistory(_lastSaved, pinsReplaced);
            _lastSaved = now;
            UpdateInfoBar();
            UpdateUndoState();
            SetStatus(L.T("Saved."));
            if (apply) QueueApply();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Commit failed", ex);
            return false;
        }
    }

    private void PushHistory(string state, bool pins)
    {
        if (string.IsNullOrEmpty(state)) return;
        _history.Add((state, pins));
        if (_history.Count > MaxUndo) _history.RemoveAt(0);
    }

    private AppSettings? CloneSettings() => CloneOf(_settings);

    private static AppSettings? CloneOf(AppSettings? live)
    {
        if (live == null) return null;
        try
        {
            var json = JsonSerializer.Serialize(live, AppSettings.JsonOptions);
            return JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)?.Normalize();
        }
        catch (Exception ex) { Log.Error("Copying settings failed", ex); return null; }
    }

    private void QueueApply()
    {
        s_live = _settings;
        s_owner = this;
        if (s_applying) { s_applyAgain = true; return; } // join the running loop (possibly started by a closed window)
        _ = RunApplyLoopAsync();
    }

    private static SettingsWindow? OpenOwner() => s_owner is { _closed: false } w ? w : null;

    /// <summary>
    /// Applies on a worker thread, using a copy so edits made meanwhile can't race with it; repeats if more edits
    /// arrived. Runs on the UI thread between applies, so each copy is taken there from the live settings.
    /// One loop per process: it keeps going after its window closes and reports to whichever window is open.
    /// </summary>
    private static async Task RunApplyLoopAsync()
    {
        s_applying = true;
        try
        {
            do
            {
                s_applyAgain = false;
                var copy = CloneOf(s_live);
                if (copy == null) break;
                OpenOwner()?.SetStatus(L.T("Applying…"));
                // Writes only the Explorer page switches that were changed here.
                var ids = TweakEngine.Changed(s_inWindows, copy.Explorer).Union(s_failedTweaks).ToList();
                SetInWindows(copy.Explorer);
                var result = await Track(Task.Run(() => TweakEngine.Apply(copy, ids, restartExplorerIfNeeded: false)));
                s_failedTweaks.UnionWith(result.Failures.Select(f => f.Id));
                var w = OpenOwner();
                if (w != null)
                {
                    if (result.NeedsRestart) w._pendingRestart = true;
                    w._applyFailures = result.Failures.Select(f => f.Message).ToList();
                    w.UpdateInfoBar();
                    w.UpdateDependents();
                }
            } while (s_applyAgain); // keeps going after close too, so the last change is never left unapplied
            var owner = OpenOwner();
            owner?.SetStatus(owner._applyFailures.Count == 0 ? L.T("All changes saved and applied.") : L.T("Saved, but some changes couldn't be applied (see above)."));
        }
        catch (Exception ex) { Log.Error("Apply failed", ex); }
        finally { s_applying = false; }
    }

    private static async Task WaitForApplyIdle()
    {
        for (int i = 0; s_applying && i < 600; i++) await Task.Delay(50);
    }

    private void SetStatus(string text)
    {
        if (_closed) return;
        StatusText.Text = text;
        // Read out what is worth interrupting for, not "Saved" after every switch or what is still going on.
        if (!text.EndsWith('…') && text != L.T("Saved.") && text != L.T("All changes saved and applied.")) ScreenReader.Say(this, text, "Status");
    }

    private void UpdateUndoState()
    {
        BtnUndo.IsEnabled = _history.Count > 0;
        if (!BtnUndo.IsEnabled) EnsureKeyboardFocus(); // it may just have lost focus by being disabled
        string now;
        try { now = Snap(); } catch { now = ""; }
        BtnRevert.IsEnabled = now != _openSnapshot;
    }

    /// <summary>While a background restore/restart runs, lock the UI so edits can't race with it.</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (Content is UIElement root) root.IsEnabled = !busy;
        if (busy) SetStatus(L.T("Working…"));
        else EnsureKeyboardFocus();
    }

    private void UpdateInfoBar()
    {
        if (_closed) return;
        var lines = new List<string>();
        if (_pendingRestart) lines.Add(L.T("Some changes only take effect after Explorer restarts. Any open File Explorer windows will close."));
        if (_problem != null) lines.Add(_problem);
        lines.AddRange(_applyFailures);
        string info = string.Join("\n", lines);
        if (info != InfoText.Text) ScreenReader.Say(this, info, "Info");
        InfoText.Text = info;
        BtnRestartNow.Visibility = _pendingRestart ? Visibility.Visible : Visibility.Collapsed;
        InfoBar.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Loads a saved state into the live settings. Pinned programs are managed by the Start menu, so they are kept as
    /// they are now, unless <paramref name="pins"/> says an import replaced them.
    /// </summary>
    private bool LoadState(string json, bool pins)
    {
        try
        {
            var old = JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)?.Normalize();
            if (old == null) return false;
            if (!pins) old.StartMenu.PinnedItems = _settings.StartMenu.PinnedItems;
            bool firstRun = _settings.General.FirstRunCompleted;
            CopyProps(_settings.General, old.General);
            CopyProps(_settings.StartMenu, old.StartMenu);
            CopyProps(_settings.Taskbar, old.Taskbar);
            CopyProps(_settings.Explorer, old.Explorer);
            _settings.General.FirstRunCompleted = firstRun;
            return true;
        }
        catch (Exception ex) { Log.Error("Loading a saved settings state failed", ex); return false; }
    }

    private static void CopyProps(object dst, object src)
    {
        foreach (var p in dst.GetType().GetProperties())
            if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(dst, p.GetValue(src));
    }

    /// <summary>Saves a state loaded from code (undo, revert, reset, import) and applies it.</summary>
    private void SaveLoaded(string status)
    {
        Rebind();
        string saved = _lastSaved;
        _lastSaved = ""; // force a save even if the text happens to match
        if (Commit()) SetStatus(status); // PushHistory ignores the "" marker, so this adds no undo step
        // Not saved (the file is locked, say): the marker must not stay. With it the next change would get no undo
        // step, and nothing could be compared with the last saved state any more.
        else if (_lastSaved.Length == 0) _lastSaved = saved;
        UpdateUndoState();
    }

    private void Undo()
    {
        if (_busy) return;
        // Record a pending edit first, so Undo removes exactly the latest change. An edit that can't be saved
        // (e.g. a half-typed tint color) is simply dropped, going back to the last saved state.
        if (!Commit())
        {
            if (LoadState(_lastSaved, pins: false))
            {
                Rebind();
                _problem = null;
                UpdateInfoBar();
                UpdateUndoState();
                SetStatus(L.T("Undone."));
            }
            return;
        }
        if (_history.Count == 0) return;
        var (state, pins) = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        if (LoadState(state, pins)) SaveLoaded(L.T("Undone."));
        if (pins) _pinsImported = _history.Any(h => h.Pins);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Commit();
        if (Snap() == _openSnapshot) return;
        PushHistory(_lastSaved, _pinsImported); // reverting can itself be undone
        if (LoadState(_openSnapshot, _pinsImported)) SaveLoaded(L.T("Back to the settings you had when you opened this window."));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async Task RestartExplorerAsync()
    {
        if (_busy) return;
        Commit();
        SetBusy(true);
        try
        {
            await WaitForApplyIdle();
            await Track(Task.Run(ExplorerRestart.Restart));
            _pendingRestart = false;
            UpdateInfoBar();
        }
        finally { SetBusy(false); SetStatus(L.T("Explorer restarted.")); }
    }

    private async void RestartNow_Click(object sender, RoutedEventArgs e)
    {
        try { await RestartExplorerAsync(); } catch (Exception ex) { Log.Error("Restart failed", ex); }
    }

    private async void RestartEzShell_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Not saved (a half-typed color, a locked file): stay, the info bar says why.
            if (_busy || Application.Current is not App app || !Commit()) return;
            SetBusy(true);
            try
            {
                await WaitForApplyIdle(); // a second apply pass could not start once exiting blocks this thread
                app.Restart();
            }
            finally { SetBusy(false); }
        }
        catch (Exception ex) { Log.Error("Restarting EzShell failed", ex); }
    }

    private void DismissInfo_Click(object sender, RoutedEventArgs e)
    {
        _pendingRestart = false;
        _applyFailures.Clear();
        _problem = null;
        UpdateInfoBar();
    }

    private static Task Track(Task t) { s_work = t; return t; }
    private static Task<T> Track<T>(Task<T> t) { s_work = t; return t; }

    /// <summary>
    /// Waits (bounded) for a running apply / restore / Explorer restart so exit can't cut it in half.
    /// Static: the work may belong to a window that has already closed.
    /// </summary>
    public static void WaitForWork(TimeSpan max)
    {
        try { s_work.Wait(max); } catch { /* the task logs its own failures */ }
    }

    /// <summary>
    /// Closes without prompting. Used when the app is told to quit (tray Exit, installer update or uninstall).
    /// Changes are already saved as they are made; an edit still waiting for the save timer is saved now
    /// but not applied: the next start does that, except for the Explorer page, which then shows what Windows has.
    /// </summary>
    public void CloseDiscardingChanges()
    {
        try { if (!_busy) Commit(apply: false); } catch (Exception ex) { Log.Error("Saving pending settings failed", ex); }
        _closeApproved = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (_busy && !_closeApproved)
        {
            // A restore / Explorer restart is running on a worker thread; closing now would hide its outcome.
            e.Cancel = true;
            return;
        }
        try { Commit(); } catch (Exception ex) { Log.Error("Saving settings on close failed", ex); }
        try { SettingsWindowState.Capture(_hwnd, Math.Max(0, Nav.SelectedIndex))?.Save(); }
        catch (Exception ex) { Log.Warn("Saving window placement failed: " + ex.Message); }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _saveTimer.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        TaskbarStyler.StatusChanged -= OnTaskbarStyleStatusChanged;
        if (ReferenceEquals(s_owner, this)) s_owner = null; // don't keep the closed window's visual tree alive
        _settings.Saved -= OnLiveSettingsSaved;
        Updater.StateChanged -= OnUpdaterStateChanged;
        base.OnClosed(e);
    }

    // ---------- presets ----------

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_busy) return;
            string id = (string)((FrameworkElement)sender).Tag;
            string name = id == "classic" ? L.T("Classic") : L.T("Plain Windows 11");
            var ok = MessageBox.Show(this,
                L.F("Apply the \"{0}\" preset?\n\nThis only changes EzShell's own features (the classic Start menu, and the options on the Taskbar page), "
                    + "not your Windows settings. You can reverse it with Undo.", name),
                "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes) return;

            Commit();
            ApplyPreset(id);
            Rebind();
            Commit();
            SetStatus(L.F("\"{0}\" applied. Use Undo to go back.", name));
            EnsureKeyboardFocus(); // so Ctrl+Z works right away, even if the card was pressed without focusing it
        }
        catch (Exception ex) { Log.Error("Preset failed", ex); }
    }

    /// <summary>Presets only touch EzShell's own features, never a Windows value or the Explorer page.</summary>
    private void ApplyPreset(string id)
    {
        var sm = _settings.StartMenu; var tb = _settings.Taskbar;
        if (id == "off")
        {
            sm.Enabled = false;
            tb.WheelVolume = WheelVolumeMode.Off;
            tb.MiddleClickMute = false;
            tb.AutoHideWhenMaximized = false;
            tb.Appearance = TaskbarAppearance.Default;
            return;
        }

        sm.Enabled = true;
        sm.WinKeyOpens = OpenTarget.ClassicMenu;
        sm.StartButtonOpens = OpenTarget.ClassicMenu;
        tb.WheelVolume = WheelVolumeMode.TrayArea;
        tb.MiddleClickMute = true;
    }

    // ---------- reset page ----------

    private async void ResetPage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_busy) return;
            string tag = (string)((FrameworkElement)sender).Tag;
            if (tag == "start")
            {
                Commit();
                var sm = _settings.StartMenu;
                var keep = (sm.Enabled, sm.PinnedItems, sm.CustomFolders);
                CopyProps(sm, new StartMenuSettings());
                (sm.Enabled, sm.PinnedItems, sm.CustomFolders) = keep;
                _settings.Normalize(); // case-insensitive right-column keys
                Rebind();
                Commit();
                SetStatus(L.T("Start menu options reset to EzShell's defaults. Use Undo to go back."));
                return;
            }
            if (tag == "taskbar")
            {
                // Only EzShell's own taskbar features live here; Windows' taskbar settings are not touched.
                Commit();
                CopyProps(_settings.Taskbar, new TaskbarSettings());
                Rebind();
                Commit();
                SetStatus(L.T("Taskbar options reset to EzShell's defaults. Use Undo to go back."));
                return;
            }

            var ok = MessageBox.Show(this,
                L.T("Reset the Explorer page?\n\nEzShell puts back the Windows values it changed on this page (it saved them before changing them), "
                    + "then shows what Windows uses now. Explorer may restart, which closes open File Explorer windows."),
                "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes || _busy) return;

            Commit();
            var scratch = CloneSettings();
            if (scratch == null) return;
            var restored = new RestoreResult(0, 0);
            SetBusy(true);
            try
            {
                await WaitForApplyIdle();
                await Track(Task.Run(() =>
                {
                    restored = TweakEngine.RestoreTweaks(restartExplorerIfNeeded: true);
                    TweakEngine.CaptureCurrentState(scratch);
                }));
            }
            finally { SetBusy(false); }

            AdoptWindowsState(scratch.Explorer, save: true);
            ShowRestored(restored,
                nothing: L.T("Nothing to reset: EzShell hasn't changed anything on this page."),
                done: L.T("Explorer page reset. EzShell's changes on that page have been undone."));
        }
        catch (Exception ex) { Log.Error("Reset page failed", ex); }
    }

    private void ShowRestored(RestoreResult result, string nothing, string done)
    {
        _pendingRestart = false;
        _applyFailures.Clear();
        if (result.Message != null) _applyFailures.Add(result.Message);
        UpdateInfoBar();
        SetStatus(result.Message != null ? L.T("Not everything was put back (see above).") : result.Restored == 0 ? nothing : done);
    }

    /// <summary>Writes the switch again although it is on already, which adds what is missing.</summary>
    private void RepairClassicMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        s_failedTweaks.Add(TweakEngine.ClassicMenuId);
        QueueApply();
    }

    // ---------- advanced ----------

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        try { await RestartExplorerAsync(); }
        catch (Exception ex) { Log.Error("Restart failed", ex); }
    }

    private static readonly JsonSerializerOptions ExportOptions = new(AppSettings.JsonOptions) { WriteIndented = true };

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = L.T("Export EzShell settings"), Filter = L.T("JSON files") + " (*.json)|*.json",
                FileName = "ezshell-settings.json", DefaultExt = ".json",
            };
            if (dlg.ShowDialog(this) != true) return;
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_settings, ExportOptions));
            SetStatus(L.T("Settings exported."));
        }
        catch (Exception ex)
        {
            Log.Error("Export failed", ex);
            MessageBox.Show(this, L.F("Couldn't export settings: {0}", ex.Message), "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog { Title = L.T("Import EzShell settings"), Filter = L.T("JSON files") + " (*.json)|*.json" };
            if (dlg.ShowDialog(this) != true) return;
            if (!_busy) Import(File.ReadAllText(dlg.FileName));
        }
        catch (Exception ex)
        {
            Log.Error("Import failed", ex);
            MessageBox.Show(this, L.F("Couldn't import settings: {0}", ex.Message), "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Throws with a message for the user when the text can't be used; then nothing has changed.</summary>
    private void Import(string text)
    {
        Commit();
        var (before, problem) = (Snap(), _problem);
        var import = SettingsImport.Read(text, _settings);
        var bad = Validate(import.Settings);
        if (bad != null) throw new InvalidDataException(bad);
        bool pinsReplaced = !import.Settings.StartMenu.PinnedItems.SequenceEqual(_settings.StartMenu.PinnedItems);
        CopyProps(_settings.General, import.Settings.General);
        CopyProps(_settings.StartMenu, import.Settings.StartMenu);
        CopyProps(_settings.Taskbar, import.Settings.Taskbar);
        CopyProps(_settings.Explorer, import.Settings.Explorer);
        Rebind();
        if (!Commit(pinsReplaced: pinsReplaced))
        {
            // Go back at once: the next change would save the imported settings, and Undo couldn't bring the old pins back.
            string reason = _problem ?? L.T("Try again in a moment.");
            LoadState(before, pins: true);
            Rebind();
            _problem = problem;
            UpdateInfoBar();
            UpdateUndoState();
            SetStatus(L.T("Nothing was imported."));
            MessageBox.Show(this, L.T("Nothing was imported.") + "\n\n" + reason, "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _pinsImported |= pinsReplaced;
        if (import.LeftOutMessage is { } leftOut)
            MessageBox.Show(this, L.T("Settings imported.") + "\n\n" + leftOut, "EzShell", MessageBoxButton.OK, MessageBoxImage.Information);
        SetStatus(L.T("Settings imported. Use Undo to go back."));
    }

    private async void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var ok = MessageBox.Show(this,
                L.T("This puts back every Windows value EzShell ever changed and restarts Explorer, which closes open File Explorer windows. "
                    + "EzShell's own features (the classic Start menu, and the options on the Taskbar page) stay as they are.\n\nContinue?"),
                L.T("Restore all Windows defaults"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.Yes || _busy) return;
            Commit();
            var scratch = CloneSettings();
            if (scratch == null) return;
            var restored = new RestoreResult(0, 0);
            SetBusy(true);
            try
            {
                await WaitForApplyIdle();
                await Track(Task.Run(() =>
                {
                    restored = TweakEngine.RestoreAll();
                    TweakEngine.CaptureCurrentState(scratch);
                }));
            }
            finally { SetBusy(false); }
            // Show what Windows uses now; not an undo step, so Undo can't write the old values back.
            AdoptWindowsState(scratch.Explorer, save: true);
            ShowRestored(restored,
                nothing: L.T("Nothing to restore: EzShell hasn't changed any Windows settings."),
                done: L.T("Windows settings restored to how they were before EzShell changed them."));
        }
        catch (Exception ex) { Log.Error("Restore failed", ex); }
    }

    // ---------- about ----------

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening " + url + " failed", ex); }
    }

    /// <summary>Opens the Windows Settings page (or program plus arguments) named in the button's Tag.</summary>
    private void OpenWindowsSettings_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string target || target.Length == 0) return;
        try
        {
            int space = target.IndexOf(' ');
            var psi = target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || space < 0
                ? new ProcessStartInfo(target)
                : new ProcessStartInfo(target[..space], target[(space + 1)..]);
            psi.UseShellExecute = true;
            Process.Start(psi);
        }
        catch (Exception ex) { Log.Error("Opening " + target + " failed", ex); }
    }

    private void OpenReleases_Click(object sender, RoutedEventArgs e) => OpenUrl(ReleasesUrl);

    // ---------- updates ----------

    private static string ChannelLabel(UpdateChannel c) => c switch
    {
        UpdateChannel.Stable => L.T("Releases only"),
        UpdateChannel.Preview => L.T("Releases and previews"),
        UpdateChannel.LatestBuild => L.T("Every new build"),
        _ => c.ToString(),
    };

    private void OnUpdaterStateChanged() => Dispatcher.BeginInvoke(() => { if (!_closed) RefreshUpdateUi(); });

    private void RefreshUpdateUi()
    {
        var status = Updater.Status;
        var info = Updater.Available;
        RowUpdate.Description = status switch
        {
            UpdateStatus.Idle => Updater.IsInstalled
                ? L.T("Check now to see if there's a newer version.")
                : L.T("This copy wasn't installed with the installer, so updates open the download page instead."),
            _ => Updater.Message,
        };
        bool busy = status is UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.Installing;
        BtnUpdate.IsEnabled = !busy;
        BtnUpdate.Content = status == UpdateStatus.Available && info != null
            ? (Updater.IsInstalled ? L.F("Install {0}", info.Version) : L.F("Download {0}", info.Version))
            : L.T("Check now");
        if (status == UpdateStatus.Available) BtnUpdate.Style = (Style)FindResource("AccentButton");
        else BtnUpdate.ClearValue(StyleProperty);
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is not App app) return;
        try
        {
            if (Updater.Status == UpdateStatus.Available && Updater.Available != null)
            {
                Commit();
                await app.InstallUpdateAsync();
            }
            else await app.CheckForUpdatesAsync(notify: false);
        }
        catch (Exception ex) { Log.Error("Update failed", ex); }
    }

    private void OpenRepo_Click(object sender, RoutedEventArgs e) => OpenUrl(RepoUrl);

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.DataDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Open log folder failed", ex); }
    }

    private string DiagnosticInfo()
    {
        var s = _settings; var g = s.General; var sm = s.StartMenu; var tb = s.Taskbar; var ex = s.Explorer;
        static string On(bool v) => v ? "on" : "off";
        static string Tri(bool? v) => v == null ? "unknown" : v.Value ? "on" : "off";
        string windows;
        try { windows = SystemInfo.Describe(); } catch { windows = Environment.OSVersion.ToString(); }
        var sb = new StringBuilder();
        sb.AppendLine($"EzShell {AppVersion()}");
        sb.AppendLine($"Windows: {windows}");
        sb.AppendLine($".NET: {Environment.Version}");
        sb.AppendLine($"Classic Start menu: {On(sm.Enabled)} (Windows key opens: {sm.WinKeyOpens}, Start button opens: {sm.StartButtonOpens}, Shift opens Windows Start {On(sm.ShiftOpensWindowsStart)}, colors: {sm.Skin}, theme: {sm.Theme}, size: {sm.Size}, animations {On(sm.Animations)}, translucency {On(sm.UseTranslucency)}, search in settings {On(sm.SearchIncludesSettings)}, files {On(sm.SearchIncludesFiles)}, commands {On(sm.SearchRunsCommands)}, recent files {On(sm.ShowRecentFiles)}, highlight new programs {On(sm.HighlightNewPrograms)})");
        sb.AppendLine($"Start menu shows: search box {On(sm.ShowSearchBox)}, pinned {On(sm.ShowPinned)} ({sm.PinnedItems.Count}), recent programs {On(sm.ShowRecentPrograms)} ({sm.RecentProgramsCount}), All Programs {On(sm.ShowAllPrograms)} (folders first {On(sm.AllProgramsFoldersFirst)}), account {On(sm.ShowUserHeader)}, power button {On(sm.ShowPowerButton)} ({sm.PowerButtonAction}), EzShell settings link {On(sm.ShowEzShellSettingsLink)}, own folders: {sm.CustomFolders.Count}");
        sb.AppendLine($"Start menu look: large icons {On(sm.LargeIcons)}, submenus on hover {On(sm.OpenSubmenusOnHover)}, accent color {On(sm.UseAccentColor)}, custom colors {sm.CustomBackgroundColor} / {sm.CustomTextColor} / {sm.CustomHighlightColor}");
        sb.AppendLine($"Taskbar style: {tb.Appearance} (tint {tb.TintColor}), scroll for volume: {tb.WheelVolume}, middle-click mute: {On(tb.MiddleClickMute)}, hide for maximized windows: {On(tb.AutoHideWhenMaximized)}");
        sb.AppendLine($"Explorer page: classic context menu {Tri(ex.ClassicContextMenu)}, hide Home {Tri(ex.HideHomeInNavPane)}, hide Gallery {Tri(ex.HideGalleryInNavPane)}, no web search {Tri(ex.DisableWebSearchInStart)}, classic Alt+Tab {Tri(ex.ClassicAltTab)}, last used window {Tri(ex.LastActiveClick)}{(TweakEngine.ClassicMenuIncomplete() ? "; classic context menu: first class only" : "")}");
        sb.AppendLine($"Language: {L.Current}, run at startup: {On(g.RunAtStartup)}, tray icon: {On(g.ShowTrayIcon)}, trim memory: {On(g.TrimMemoryWhenIdle)}");
        sb.AppendLine($"Respond to automated input: {On(g.AcceptAutomatedInput)}");
        sb.AppendLine($"Updates: automatic checks {On(g.CheckForUpdates)}, channel {g.UpdateChannel} (this build: {Updater.BuildChannel}), installed {(Updater.IsInstalled ? "yes" : "no (portable)")}");
        return sb.ToString();
    }

    /// <summary>The label a drop-down shows for a value (the same words the user sees), else the value's name.</summary>
    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var text = DiagnosticInfo();
        // The clipboard can be briefly locked by another app (COMException / ExternalException): retry a few times.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                CopyStatus.Text = L.T("Copied");
                ScreenReader.Say(this, CopyStatus.Text, "Copy");
                return;
            }
            catch (Exception ex) when (attempt < 4 && ex is System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                Log.Warn("Copy diagnostic info failed: " + ex.Message);
                CopyStatus.Text = L.T("Couldn't copy");
                ScreenReader.Say(this, CopyStatus.Text, "Copy");
                return;
            }
        }
    }
}
