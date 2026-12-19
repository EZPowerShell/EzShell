using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using EzShell.Core;
using EzShell.Tweaks;

namespace EzShell.Settings;

public sealed record Choice(object Value, string Label);

public partial class SettingsWindow : Window
{
    private static readonly Choice[] OpenTargets =
    {
        new(OpenTarget.ClassicMenu, "Classic menu"), new(OpenTarget.WindowsStart, "Windows Start"),
    };

    private static readonly (string Id, string Label)[] RightItems =
    {
        ("UserFolder", "Personal folder"), ("Documents", "Documents"), ("Pictures", "Pictures"), ("Music", "Music"),
        ("Videos", "Videos"), ("Downloads", "Downloads"), ("Computer", "Computer"), ("Network", "Network"),
        ("ControlPanel", "Control Panel"), ("Settings", "Settings"), ("DevicesAndPrinters", "Devices and Printers"),
        ("DefaultPrograms", "Default Programs"), ("Run", "Run"),
    };

    private readonly AppSettings _settings;
    private string _snapshot = "";
    private bool _pendingRestart;
    private List<string> _failures = new();
    private bool _busy;
    private bool _closeApproved;
    private bool _mica;
    private IntPtr _hwnd;
    private FrameworkElement[] _pages = Array.Empty<FrameworkElement>();

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        _pages = new FrameworkElement[] { PageWelcome, PageStart, PageTaskbar, PageExplorer, PageExtras, PageAdvanced };

        CbWinKey.ItemsSource = OpenTargets;
        CbStartBtn.ItemsSource = OpenTargets;
        CbTheme.ItemsSource = new Choice[]
        {
            new(ThemeMode.Auto, "Match Windows"), new(ThemeMode.Light, "Light"), new(ThemeMode.Dark, "Dark"),
        };
        CbPower.ItemsSource = new Choice[]
        {
            new(PowerAction.ShutDown, "Shut down"), new(PowerAction.Restart, "Restart"), new(PowerAction.Sleep, "Sleep"),
            new(PowerAction.Hibernate, "Hibernate"), new(PowerAction.SignOut, "Sign out"), new(PowerAction.Lock, "Lock"),
        };
        CbAlign.ItemsSource = new Choice[] { new(TaskbarAlignment.Left, "Left"), new(TaskbarAlignment.Center, "Center") };
        CbSearch.ItemsSource = new Choice[]
        {
            new(SearchButtonMode.Hidden, "Hidden"), new(SearchButtonMode.Icon, "Search icon only"),
            new(SearchButtonMode.Box, "Search box"), new(SearchButtonMode.IconAndLabel, "Icon and label"),
        };
        var combine = new Choice[]
        {
            new(CombineMode.Always, "Always combine"), new(CombineMode.WhenFull, "Combine when taskbar is full"),
            new(CombineMode.Never, "Never combine"),
        };
        CbCombine.ItemsSource = combine;
        CbCombineOther.ItemsSource = combine;
        CbAppearance.ItemsSource = new Choice[]
        {
            new(TaskbarAppearance.Default, "Windows default"), new(TaskbarAppearance.Transparent, "Transparent"),
            new(TaskbarAppearance.Acrylic, "Acrylic"), new(TaskbarAppearance.Blur, "Blur"), new(TaskbarAppearance.Opaque, "Opaque"),
        };

        CbWheel.ItemsSource = new Choice[]
        {
            new(WheelVolumeMode.Off, "Off"), new(WheelVolumeMode.Taskbar, "Anywhere on the taskbar"),
            new(WheelVolumeMode.TrayArea, "Over the clock and tray icons"),
        };
        CbWheel.SelectionChanged += (_, _) => UpdateWheelDependents();

        CbStartLayout.ItemsSource = new Choice[]
        {
            new(0, "Default"), new(1, "More pins"), new(2, "More recommendations"),
        };

        // Settings added in newer versions may be null (never captured): fill them with the current Windows state.
        TweakEngine.CaptureMissing(_settings);
        _settings.Normalize();

        VersionText.Text = "Version " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");

        ApplyTheme();
        BindAll();
        Nav.SelectedIndex = 0;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private void BindAll()
    {
        DataContext = null;
        DataContext = _settings;
        BuildRightColumn();
        BuildCustomFolders();
        UpdateWheelDependents();
        UpdateSwatch();
        _snapshot = Snap();
    }

    private string Snap() => JsonSerializer.Serialize(_settings, AppSettings.JsonOptions);

    // ---------- theme ----------

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(ApplyTheme);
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

    private void ApplyTheme()
    {
        try
        {
            bool dark = IsDarkTheme();
            var accent = SystemParameters.WindowGlassColor;
            var accentBrush = new SolidColorBrush(Color.FromRgb(accent.R, accent.G, accent.B));
            accentBrush.Freeze();
            Resources["AccentBrush"] = accentBrush;
            if (dark)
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
                NativeMethods.DwmSetWindowAttribute(_hwnd, 20, ref useDark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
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
            int backdrop = 2; // Mica
            int hr = NativeMethods.DwmSetWindowAttribute(_hwnd, 38, ref backdrop, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE
            if (hr == 0)
            {
                var src = HwndSource.FromHwnd(_hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                NativeMethods.DwmExtendFrameIntoClientArea(_hwnd, ref m);
                _mica = true;
            }
        }
        catch (Exception ex) { Log.Warn("Mica unavailable: " + ex.Message); }
        ApplyTheme();
    }

    // ---------- navigation ----------

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages.Length == 0) return;
        int i = Nav.SelectedIndex;
        for (int p = 0; p < _pages.Length; p++)
            _pages[p].Visibility = p == i ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- right column ----------

    private void BuildRightColumn()
    {
        RightColumnList.Children.Clear();
        var modes = new Choice[]
        {
            new(RightItemMode.Link, "Link"), new(RightItemMode.Menu, "Menu"), new(RightItemMode.Hidden, "Hidden"),
        };
        foreach (var (id, label) in RightItems)
        {
            var mode = _settings.StartMenu.RightColumn.TryGetValue(id, out var m) ? m : RightItemMode.Hidden;
            var cb = new ComboBox
            {
                MinWidth = 130, ItemsSource = modes, SelectedValuePath = "Value", DisplayMemberPath = "Label",
                SelectedValue = mode,
            };
            string key = id;
            cb.SelectionChanged += (_, _) =>
            {
                if (cb.SelectedValue is RightItemMode chosen) _settings.StartMenu.RightColumn[key] = chosen;
            };
            RightColumnList.Children.Add(new SettingRow { Title = label, Content = cb });
        }
    }

    private void UpdateWheelDependents() =>
        CkMiddleMute.IsEnabled = _settings.Taskbar.WheelVolume != WheelVolumeMode.Off;

    // ---------- custom folders ----------

    private void BuildCustomFolders()
    {
        CustomFolderList.Children.Clear();
        var list = _settings.StartMenu.CustomFolders;
        var modes = new Choice[]
        {
            new(RightItemMode.Link, "Link"), new(RightItemMode.Menu, "Menu"), new(RightItemMode.Hidden, "Hidden"),
        };
        for (int i = 0; i < list.Count; i++)
        {
            var folder = list[i];
            int index = i;
            var cb = new ComboBox
            {
                MinWidth = 100, ItemsSource = modes, SelectedValuePath = "Value", DisplayMemberPath = "Label",
                SelectedValue = folder.Mode, Margin = new Thickness(0, 0, 8, 0),
            };
            cb.SelectionChanged += (_, _) => { if (cb.SelectedValue is RightItemMode m) folder.Mode = m; };
            Button Small(string glyph, string tip, bool enabled, Action act)
            {
                var b = new Button
                {
                    Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), TextWrapping = TextWrapping.NoWrap },
                    ToolTip = tip, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2, 0, 0, 0), IsEnabled = enabled,
                };
                System.Windows.Automation.AutomationProperties.SetName(b, tip);
                b.Click += (_, _) => { act(); BuildCustomFolders(); };
                return b;
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(cb);
            // Look the folder up at click time: the open Start menu can change this list meanwhile.
            buttons.Children.Add(Small("\uE70E", "Move up", index > 0, () =>
                { int i = list.IndexOf(folder); if (i > 0) { list.RemoveAt(i); list.Insert(i - 1, folder); } }));
            buttons.Children.Add(Small("\uE70D", "Move down", index < list.Count - 1, () =>
                { int i = list.IndexOf(folder); if (i >= 0 && i < list.Count - 1) { list.RemoveAt(i); list.Insert(i + 1, folder); } }));
            buttons.Children.Add(Small("\uE74D", "Remove", true, () => list.Remove(folder)));
            string title = string.IsNullOrWhiteSpace(folder.Name) ? folder.Path : folder.Name!;
            CustomFolderList.Children.Add(new SettingRow
            {
                Title = title, Description = string.IsNullOrWhiteSpace(folder.Name) ? "" : folder.Path, Content = buttons,
            });
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = "Add a folder to the Start menu" };
            if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;
            var path = dlg.FolderName.TrimEnd('\\');
            if (path.Length == 2 && path[1] == ':') path += "\\"; // keep drive roots valid
            var list = _settings.StartMenu.CustomFolders;
            if (list.Any(f => string.Equals(f.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                return;
            list.Add(new CustomFolder { Path = path, Name = System.IO.Path.GetFileName(path.TrimEnd('\\')), Mode = RightItemMode.Menu });
            BuildCustomFolders();
        }
        catch (Exception ex) { Log.Error("Add folder failed", ex); }
    }

    // ---------- Windows extras ----------

    private void SetAllExtras(bool value)
    {
        var c = _settings.Cleanup;
        c.DisableStartSuggestions = c.DisableTips = c.DisableLockScreenTips = c.DisableSettingsSuggestions =
            c.DisableWelcomeExperience = c.DisableExplorerAds = c.DisableStartAccountNotifications =
            c.DisableOneDrivePrompts = value;
        RefreshBindings();
    }

    /// <summary>Re-reads every binding after settings were changed from code.</summary>
    private void RefreshBindings()
    {
        DataContext = null;
        DataContext = _settings;
        UpdateWheelDependents();
        UpdateSwatch();
    }

    private void ExtrasOff_Click(object sender, RoutedEventArgs e) => SetAllExtras(false);
    private void ExtrasOn_Click(object sender, RoutedEventArgs e) => SetAllExtras(true);

    private void TintBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateSwatch();

    private void UpdateSwatch()
    {
        try
        {
            if (!IsValidTint(TintBox.Text))
            {
                // ParseColor silently falls back to a default colour; show "invalid" instead of a misleading swatch.
                TintSwatch.Background = Brushes.Transparent;
                TintSwatch.BorderBrush = Brushes.Red;
                return;
            }
            TintSwatch.SetResourceReference(Border.BorderBrushProperty, "ControlBorderBrush");
            TaskbarStyler.ParseColor(TintBox.Text, out byte a, out byte r, out byte g, out byte b);
            TintSwatch.Background = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        }
        catch { }
    }

    private static bool IsValidTint(string? text) =>
        text != null && System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), "^#?([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");

    /// <summary>Returns a user-facing problem with the settings, or null when they are safe to save and apply.</summary>
    private static string? Validate(AppSettings s)
    {
        if (s.General == null || s.StartMenu == null || s.Taskbar == null || s.Explorer == null || s.Cleanup == null)
            return "A settings section is missing.";
        var sm = s.StartMenu; var tb = s.Taskbar;
        if (!Enum.IsDefined(sm.WinKeyOpens) || !Enum.IsDefined(sm.StartButtonOpens) || !Enum.IsDefined(sm.Theme)
            || !Enum.IsDefined(sm.PowerButtonAction) || !Enum.IsDefined(tb.Alignment) || !Enum.IsDefined(tb.Search)
            || !Enum.IsDefined(tb.Combine) || !Enum.IsDefined(tb.CombineOtherMonitors) || !Enum.IsDefined(tb.Appearance))
            return "A setting has an unknown option value.";
        if (sm.RecentProgramsCount < 0 || sm.RecentProgramsCount > 30)
            return "The number of recent programs must be between 0 and 30.";
        if (!Enum.IsDefined(tb.WheelVolume))
            return "A setting has an unknown option value.";
        if (sm.CustomFolders == null || sm.CustomFolders.Any(f => f == null || string.IsNullOrWhiteSpace(f.Path) || !Enum.IsDefined(f.Mode)))
            return "Every folder in the Start menu's right column needs a path.";
        if (s.Explorer.StartLayout is < 0 or > 2)
            return "The Windows Start layout must be 0, 1 or 2.";
        if (sm.RightColumn == null || sm.RightColumn.Values.Any(v => !Enum.IsDefined(v)))
            return "The Start menu right column has invalid entries.";
        if (!IsValidTint(tb.TintColor))
            return "The taskbar tint color must look like #AARRGGBB (or #RRGGBB).";
        return null;
    }

    // ---------- apply ----------

    private async Task<ApplyResult?> ApplyAsync()
    {
        if (_busy) return null;
        var problem = Validate(_settings);
        if (problem != null)
        {
            _failures = new List<string> { "Not applied: " + problem };
            UpdateInfoBar();
            return null;
        }
        SetBusy(true);
        try
        {
            try { _settings.Save(); }
            catch (Exception ex)
            {
                Log.Error("Saving settings failed", ex);
                _failures = new List<string> { "Couldn't save settings: " + ex.Message };
                UpdateInfoBar();
                return null;
            }
            _snapshot = Snap();
            if (!_settings.General.ManageTweaks)
            {
                _failures.Clear();
                UpdateInfoBar();
                return new ApplyResult();
            }
            var result = await Track(Task.Run(() => TweakEngine.ApplyAll(_settings, restartExplorerIfNeeded: false)));
            if (result.NeedsRestart) _pendingRestart = true;
            _failures = result.Failures.Select(f => f.Message).ToList();
            UpdateInfoBar();
            return result;
        }
        catch (Exception ex)
        {
            Log.Error("Apply failed", ex);
            return null;
        }
        finally { SetBusy(false); }
    }

    /// <summary>While a background apply/restore runs, lock the UI so edits can't race with the worker thread.</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (Content is UIElement root) root.IsEnabled = !busy;
    }

    private void UpdateInfoBar()
    {
        var lines = new List<string>();
        if (_pendingRestart) lines.Add("Some changes need Explorer to restart.");
        lines.AddRange(_failures);
        InfoText.Text = string.Join("\n", lines);
        BtnRestartNow.Visibility = _pendingRestart ? Visibility.Visible : Visibility.Collapsed;
        InfoBar.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RestartExplorerAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await Track(Task.Run(ExplorerRestart.Restart));
            _pendingRestart = false;
            UpdateInfoBar();
        }
        finally { SetBusy(false); }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        var r = await ApplyAsync();
        if (r == null) return;
        _closeApproved = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void RestartNow_Click(object sender, RoutedEventArgs e)
    {
        try { await RestartExplorerAsync(); } catch (Exception ex) { Log.Error("Restart failed", ex); }
    }

    private void DismissInfo_Click(object sender, RoutedEventArgs e)
    {
        _pendingRestart = false;
        _failures.Clear();
        UpdateInfoBar();
    }

    /// <summary>
    /// Closes without prompting, discarding unapplied edits. Used when the app is told to quit
    /// (tray Exit, installer update or uninstall), where a modal prompt would block the shutdown.
    /// </summary>
    private Task _work = Task.CompletedTask;
    private Task Track(Task t) { _work = t; return t; }
    private Task<T> Track<T>(Task<T> t) { _work = t; return t; }

    /// <summary>Waits (bounded) for a running apply / restore / Explorer restart so exit can't cut it in half.</summary>
    public void WaitForWork(TimeSpan max)
    {
        try { _work.Wait(max); } catch { /* the task logs its own failures */ }
    }

    public void CloseDiscardingChanges()
    {
        try { if (!_busy) RestoreSnapshot(); } catch (Exception ex) { Log.Error("Discarding settings edits failed", ex); }
        _closeApproved = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeApproved || e.Cancel) return;
        if (_busy) { e.Cancel = true; return; } // an apply/restart is still running on a worker thread
        try
        {
            if (Snap() == _snapshot) return;
            var answer = MessageBox.Show(this, "Apply your changes before closing?", "EzShell",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer == MessageBoxResult.Yes)
            {
                var problem = Validate(_settings);
                if (problem != null)
                {
                    MessageBox.Show(this, "Can't apply: " + problem, "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }
                try { _settings.Save(); }
                catch (Exception ex)
                {
                    // Don't close and silently drop the user's edits.
                    Log.Error("Saving settings failed", ex);
                    MessageBox.Show(this, "Couldn't save settings: " + ex.Message, "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }
                if (_settings.General.ManageTweaks) TweakEngine.ApplyAll(_settings, restartExplorerIfNeeded: false);
            }
            else RestoreSnapshot();
        }
        catch (Exception ex) { Log.Error("Closing settings window failed", ex); }
    }

    private void RestoreSnapshot()
    {
        // Normalize keeps the right-column dictionary's case-insensitive comparer and defaults.
        var old = JsonSerializer.Deserialize<AppSettings>(_snapshot, AppSettings.JsonOptions)?.Normalize();
        if (old == null) return;
        CopyProps(_settings.General, old.General);
        CopyProps(_settings.StartMenu, old.StartMenu);
        CopyProps(_settings.Taskbar, old.Taskbar);
        CopyProps(_settings.Explorer, old.Explorer);
        CopyProps(_settings.Cleanup, old.Cleanup);
    }

    private static void CopyProps(object dst, object src)
    {
        foreach (var p in dst.GetType().GetProperties())
            if (p.CanRead && p.CanWrite) p.SetValue(dst, p.GetValue(src));
    }

    // ---------- presets ----------

    private async void Preset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_busy) return;
            string id = (string)((FrameworkElement)sender).Tag;
            string name = id switch { "win7" => "Windows 7 style", "win10" => "Windows 10 style", _ => "Proper Windows 11" };
            var ok = MessageBox.Show(this,
                $"Apply the \"{name}\" preset?\n\nThis changes your Start menu, taskbar and Explorer settings. Explorer may need to restart.",
                "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes) return;

            ApplyPreset(id);
            _settings.General.ManageTweaks = true;
            BindAll();
            var result = await ApplyAsync();
            if (result?.NeedsRestart == true)
            {
                var restart = MessageBox.Show(this, "Some changes need Explorer to restart. Restart it now?\n\nOpen File Explorer windows will close.",
                    "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (restart == MessageBoxResult.Yes) await RestartExplorerAsync();
            }
        }
        catch (Exception ex) { Log.Error("Preset failed", ex); }
    }

    private void ApplyPreset(string id)
    {
        var sm = _settings.StartMenu; var tb = _settings.Taskbar; var ex = _settings.Explorer;
        if (id == "win11")
        {
            sm.Enabled = false;
            tb.Alignment = TaskbarAlignment.Center;
            tb.ShowTaskView = true; tb.ShowWidgets = true; tb.ShowCopilot = true;
            tb.Search = SearchButtonMode.Icon;
            tb.Combine = CombineMode.Always; tb.CombineOtherMonitors = CombineMode.Always;
            tb.ShowSecondsInClock = false; tb.EndTaskInMenu = false; tb.ShowOnAllDisplays = true;
            tb.Appearance = TaskbarAppearance.Default;
            ex.ClassicContextMenu = false; ex.ShowFileExtensions = false; ex.LaunchToThisPC = false;
            ex.CompactMode = false; ex.FullPathInTitleBar = false;
            ex.HideHomeInNavPane = false; ex.HideGalleryInNavPane = false; ex.DisableWebSearchInStart = false;
            ex.ClassicAltTab = false; tb.WheelVolume = WheelVolumeMode.Off; tb.MiddleClickMute = false;
            // false reverts only what EzShell changed, so a user's own choices survive.
            var c11 = _settings.Cleanup;
            c11.DisableStartSuggestions = c11.DisableTips = c11.DisableLockScreenTips = c11.DisableSettingsSuggestions =
                c11.DisableWelcomeExperience = c11.DisableExplorerAds = c11.DisableStartAccountNotifications = false;
            return;
        }

        sm.Enabled = true;
        sm.WinKeyOpens = OpenTarget.ClassicMenu;
        sm.StartButtonOpens = OpenTarget.ClassicMenu;
        tb.Alignment = TaskbarAlignment.Left;
        tb.ShowTaskView = false; tb.ShowWidgets = false; tb.ShowCopilot = false;
        if (id == "win7")
        {
            tb.Search = SearchButtonMode.Hidden;
            tb.Combine = CombineMode.Never; tb.CombineOtherMonitors = CombineMode.Never;
        }
        else
        {
            tb.Search = SearchButtonMode.Icon;
            tb.Combine = CombineMode.WhenFull; tb.CombineOtherMonitors = CombineMode.WhenFull;
        }
        tb.WheelVolume = WheelVolumeMode.TrayArea;
        if (id == "win7") { ex.ClassicAltTab = true; tb.MiddleClickMute = true; }
        var cl = _settings.Cleanup;
        cl.DisableStartSuggestions = cl.DisableTips = cl.DisableLockScreenTips = cl.DisableSettingsSuggestions =
            cl.DisableWelcomeExperience = cl.DisableExplorerAds = cl.DisableStartAccountNotifications = true;
        // DisableOneDrivePrompts is deliberately not part of presets: it stops OneDrive starting, so files stop syncing.
        ex.ClassicContextMenu = true; ex.ShowFileExtensions = true; ex.LaunchToThisPC = true; ex.CompactMode = true;
    }

    // ---------- advanced ----------

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        try { await RestartExplorerAsync(); }
        catch (Exception ex) { Log.Error("Restart failed", ex); }
    }

    private static readonly JsonSerializerOptions ImportOptions = new(AppSettings.JsonOptions) { WriteIndented = true };

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export EzShell settings", Filter = "JSON files (*.json)|*.json",
                FileName = "ezshell-settings.json", DefaultExt = ".json",
            };
            if (dlg.ShowDialog(this) != true) return;
            System.IO.File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_settings, ImportOptions));
        }
        catch (Exception ex)
        {
            Log.Error("Export failed", ex);
            MessageBox.Show(this, "Couldn't export settings: " + ex.Message, "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog { Title = "Import EzShell settings", Filter = "JSON files (*.json)|*.json" };
            if (dlg.ShowDialog(this) != true) return;
            if (_busy) return;
            var text = System.IO.File.ReadAllText(dlg.FileName);
            // An unrelated JSON object would otherwise deserialize to all-defaults and silently reset everything.
            using (var doc = JsonDocument.Parse(text))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !new[] { "General", "StartMenu", "Taskbar", "Explorer" }.Any(k =>
                        doc.RootElement.EnumerateObject().Any(p => p.NameEquals(k) || string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException("This doesn't look like a EzShell settings file.");
            }
            var imported = JsonSerializer.Deserialize<AppSettings>(text, AppSettings.JsonOptions);
            if (imported == null) throw new InvalidDataException("The file is empty.");
            if (imported.General == null || imported.StartMenu == null || imported.Taskbar == null || imported.Explorer == null || imported.Cleanup == null)
                throw new InvalidDataException("The file is missing a settings section.");
            imported.Normalize();
            var bad = Validate(imported);
            if (bad != null) throw new InvalidDataException(bad);
            // Keep this machine's own startup / first-run state.
            imported.General.RunAtStartup = _settings.General.RunAtStartup;
            imported.General.ShowTrayIcon = _settings.General.ShowTrayIcon;
            imported.General.FirstRunCompleted = _settings.General.FirstRunCompleted;
            CopyProps(_settings.General, imported.General);
            CopyProps(_settings.StartMenu, imported.StartMenu);
            CopyProps(_settings.Taskbar, imported.Taskbar);
            CopyProps(_settings.Explorer, imported.Explorer);
            CopyProps(_settings.Cleanup, imported.Cleanup);
            TweakEngine.CaptureMissing(_settings);
            BindAll();
            await ApplyAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Import failed", ex);
            MessageBox.Show(this, "Couldn't import settings: " + ex.Message, "EzShell", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppSettings.DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.DataDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Open log folder failed", ex); }
    }

    private async void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var ok = MessageBox.Show(this,
                "This puts every Windows setting EzShell changed back to what it was before, turns off \"Manage Windows tweaks\" and restarts Explorer.\n\nContinue?",
                "Restore all Windows defaults", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.Yes || _busy) return;
            SetBusy(true);
            try
            {
                await Track(Task.Run(TweakEngine.RestoreAll));
                await Track(Task.Run(() => TweakEngine.CaptureCurrentState(_settings)));
                _settings.General.ManageTweaks = false;
                _settings.Save();
                _pendingRestart = false;
                _failures.Clear();
            }
            finally { SetBusy(false); }
            BindAll();
            UpdateInfoBar();
        }
        catch (Exception ex) { Log.Error("Restore failed", ex); }
    }
}
