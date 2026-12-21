using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using EzShell.Core;
using EzShell.Settings;
using EzShell.StartMenu;
using EzShell.Tweaks;
using WinForms = System.Windows.Forms;

namespace EzShell;

/// <summary>
/// Entry point. Command line:
///   (none)        run the background host (tray icon, classic Start menu, taskbar features)
///   --settings    open the settings window (in the running instance if there is one)
///   --exit        ask a running instance to quit
///   --restore     undo every tweak EzShell made and remove autostart, then quit (used by the uninstaller);
///                 exit code 1 when something couldn't be put back
/// </summary>
public partial class App : Application
{
    // installer\EzShell.iss uses the mutex and the exit event by name to close a running copy.
    private const string MutexName = @"Local\EzShell.SingleInstance";
    private const string ShowSettingsEventName = @"Local\EzShell.ShowSettings";
    private const string ExitEventName = @"Local\EzShell.Exit";

    private Mutex? _mutex;
    private EventWaitHandle? _showSettingsEvent;
    private EventWaitHandle? _exitEvent;
    private AppSettings _settings = null!;
    private StartMenuController? _startMenu;
    private TaskbarStyler? _taskbarStyler;
    private TaskbarAutoHide? _taskbarAutoHide;
    private WinForms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;   // the frame we loaded for _tray (null while it shows the fallback)
    private int _trayIconSize;
    private DispatcherTimer? _trayIconTimer;
    private SettingsWindow? _settingsWindow;
    private MemoryTrimmer? _trimmer;
    private RegisteredWaitHandle? _showWait, _exitWait;
    private volatile bool _settingsOpen;
    private bool _lastRunAtStartup;
    private DispatcherTimer? _updateTimer;
    private WinForms.ToolStripMenuItem? _updateMenuItem;
    private UpdateChannel _lastUpdateChannel;
    private bool _lastCheckForUpdates;
    private string? _notifiedVersion;      // the update the tray balloon already announced (once per version)
    private bool _balloonIsUpdate;         // what clicking the current balloon does

    /// <summary>First check this long after startup (sign-in is busy enough), then once a day.</summary>
    private static readonly TimeSpan FirstUpdateCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("Unhandled exception", a.ExceptionObject as Exception);

        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();

        if (args.Contains("--exit"))
        {
            SignalIfExists(ExitEventName);
            WaitForRunningInstanceToExit();
            Shutdown();
            return;
        }

        // Before anything reads %AppData%\EzShell (including --restore, which needs the tweak backup).
        LegacyMigration.Run();

        if (args.Contains("--restore"))
        {
            SignalIfExists(ExitEventName);
            WaitForRunningInstanceToExit();
            bool restored = false;
            try
            {
                TaskbarAutoHide.RestoreIfNeeded(); // first: RestoreAll may restart Explorer, which reads this option
                restored = TweakEngine.RestoreAll();
                restored &= StartupRegistration.Set(false);
            }
            catch (Exception ex)
            {
                Log.Error("Restore failed", ex);
                restored = false;
            }
            Shutdown(restored ? 0 : 1);
            return;
        }

        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Another instance is running: ask it to show settings and leave.
            SignalIfExists(ShowSettingsEventName);
            Shutdown();
            return;
        }

        bool showSettings;
        try
        {
            showSettings = StartHost(args);
        }
        catch (Exception ex)
        {
            // Without this, an exception here is swallowed by OnDispatcherUnhandledException and leaves an
            // invisible process (no tray icon) that holds the single-instance mutex until logoff.
            Log.Error("Fatal error during startup", ex);
            MessageBox.Show(L.F("EzShell could not start:\n\n{0}\n\nDetails are in {1}", ex.Message, AppSettings.DataDir + "\\ezshell.log"),
                "EzShell", MessageBoxButton.OK, MessageBoxImage.Error);
            ExitApp();
            return;
        }
        // Outside the try: a broken settings window must not take the Start menu and tray down with it.
        if (showSettings) ShowSettings();
    }

    /// <summary>Starts the background host. Returns true when the settings window should open.</summary>
    private bool StartHost(string[] args)
    {
        Log.Info($"EzShell {typeof(App).Assembly.GetName().Version} starting on {SystemInfo.Describe()}");
        _settings = AppSettings.Load();
        L.Init(_settings.General.Language);

        bool firstRun = !_settings.General.FirstRunCompleted && !_settings.FileUnreadable;
        if (firstRun)
        {
            // Nothing in Windows is changed at startup: the settings window reads Windows' own values when it
            // opens, and EzShell writes a Windows value only when the user switches it there.
            _settings.General.FirstRunCompleted = true;
            _settings.Save();
        }

        _lastRunAtStartup = _settings.General.RunAtStartup;
        // Unreadable settings: the user may have turned this off, so leave the entry as it is.
        if (_lastRunAtStartup && !_settings.FileUnreadable) StartupRegistration.Repair();
        _trimmer = new MemoryTrimmer(() => _settings.General.TrimMemoryWhenIdle,
            () => _settingsOpen || _startMenu?.MenuOpen == true);
        _settings.Saved += (_, _) => OnSettingsSaved();

        try
        {
            _taskbarStyler = new TaskbarStyler(_settings);
            _taskbarStyler.Start();
        }
        catch (Exception ex) { Log.Error("TaskbarStyler failed to start", ex); }

        try
        {
            _taskbarAutoHide = new TaskbarAutoHide(_settings);
            _taskbarAutoHide.Start(); // also puts the taskbar back after a crash, whatever the setting is now
        }
        catch (Exception ex) { Log.Error("TaskbarAutoHide failed to start", ex); }

        try
        {
            _startMenu = new StartMenuController(_settings);
            _startMenu.MemoryActivity += () => _trimmer?.NotifyActivity();
            _startMenu.Start();
        }
        catch (Exception ex) { Log.Error("StartMenuController failed to start", ex); }

        CreateTray();
        if (_settings.FileUnreadable && _tray is { Visible: true })
            _tray.ShowBalloonTip(10_000, L.T("EzShell couldn't read your settings"),
                L.T("Another program may be using the file. EzShell runs with its standard settings for now and won't overwrite yours. Exit EzShell and start it again to try once more."),
                WinForms.ToolTipIcon.Warning);
        StartUpdateChecks();
        ListenForSignals();
        _trimmer.NotifyActivity(); // startup is the allocation peak: trim once it has settled

        return firstRun || args.Contains("--settings");
    }

    private void OnSettingsSaved()
    {
        // Saved can come from any thread; only touch the registry / tray when the value really changed.
        bool run = _settings.General.RunAtStartup;
        if (run != _lastRunAtStartup) { _lastRunAtStartup = run; StartupRegistration.Set(run); }
        bool tray = _settings.General.ShowTrayIcon;
        if (_tray != null && _tray.Visible != tray) _tray.Visible = tray;
        // A different channel, or checks just turned on: look now rather than at the next daily check.
        var channel = _settings.General.EffectiveUpdateChannel;
        bool check = _settings.General.CheckForUpdates;
        bool channelChanged = channel != _lastUpdateChannel, turnedOn = check && !_lastCheckForUpdates;
        _lastUpdateChannel = channel;
        _lastCheckForUpdates = check;
        if (turnedOn || (channelChanged && (check || Updater.LastChecked != null)))
            Dispatcher.BeginInvoke(() => _ = CheckForUpdatesAsync(notify: false));
        _trimmer?.NotifyActivity();
    }

    // ---------- updates ----------

    private void StartUpdateChecks()
    {
        _lastUpdateChannel = _settings.General.EffectiveUpdateChannel;
        _lastCheckForUpdates = _settings.General.CheckForUpdates;
        Updater.StateChanged += () => Dispatcher.BeginInvoke(UpdateTrayUpdateItem);
        _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstUpdateCheck };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = UpdateCheckInterval;
            if (_settings.General.CheckForUpdates) _ = CheckForUpdatesAsync(notify: true);
        };
        _updateTimer.Start();
    }

    /// <summary>Checks for an update; with <paramref name="notify"/>, a tray balloon announces a new one (once per version).</summary>
    public async Task CheckForUpdatesAsync(bool notify)
    {
        var found = await Updater.CheckAsync(_settings.General.EffectiveUpdateChannel);
        if (!notify || found == null || found.Version == _notifiedVersion || _tray is not { Visible: true }) return;
        _notifiedVersion = found.Version;
        _balloonIsUpdate = true;
        _tray.ShowBalloonTip(10_000, L.F("EzShell {0} is available", found.Version),
            Updater.IsInstalled ? L.T("Click here to install it. EzShell will restart by itself.") : L.T("Click here to open the download page."),
            WinForms.ToolTipIcon.Info);
    }

    /// <summary>Downloads, verifies and installs the update found by the last check. EzShell closes when the installer starts.</summary>
    public async Task InstallUpdateAsync()
    {
        var info = Updater.Available;
        if (info == null) return;
        if (!Updater.IsInstalled) { Updater.OpenReleasePage(info); return; }
        bool installed = await Updater.DownloadAndInstallAsync(info, _settings.General.EffectiveUpdateChannel);
        if (!installed && _tray is { Visible: true })
        {
            _balloonIsUpdate = false;
            _tray.ShowBalloonTip(10_000, L.T("EzShell couldn't update"), Updater.Message, WinForms.ToolTipIcon.Warning);
        }
    }

    private void UpdateTrayUpdateItem()
    {
        if (_updateMenuItem == null) return;
        var info = Updater.Status == UpdateStatus.Available ? Updater.Available : null;
        _updateMenuItem.Visible = info != null;
        if (info != null) _updateMenuItem.Text = L.F("Install EzShell {0}", info.Version);
    }

    private void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(L.T("Open Start menu"), null, (_, _) => _startMenu?.Toggle());
        menu.Items.Add(L.T("Settings…"), null, (_, _) => ShowSettings());
        menu.Items.Add(L.T("Restart Explorer"), null, (_, _) => RestartExplorerFromTray());
        _updateMenuItem = new WinForms.ToolStripMenuItem(L.T("Install update"), null, (_, _) => _ = InstallUpdateAsync()) { Visible = false };
        menu.Items.Add(_updateMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(L.T("Exit EzShell"), null, (_, _) => ExitApp());

        _tray = new WinForms.NotifyIcon
        {
            Text = "EzShell",
            ContextMenuStrip = menu,
            Visible = _settings.General.ShowTrayIcon,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == WinForms.MouseButtons.Left) ShowSettings(); };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonIsUpdate) _ = InstallUpdateAsync();
            else ShowSettings(SettingsWindow.AboutPage);
        };
        UpdateTrayIcon();

        // A display scale change or a moved primary taskbar changes the tray's icon size: reload the frame.
        // Explorer rescales its taskbar after these broadcasts, so look again once it has settled.
        _trayIconTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _trayIconTimer.Tick += (_, _) => { _trayIconTimer.Stop(); UpdateTrayIcon(); };
        SystemEvents.DisplaySettingsChanged += OnDisplayOrPreferenceChanged;
        SystemEvents.UserPreferenceChanged += OnDisplayOrPreferenceChanged;
    }

    private Task _explorerRestart = Task.CompletedTask;
    private bool _askingExplorerRestart;

    private void RestartExplorerFromTray()
    {
        // The tray menu still works while the question is open or Explorer is restarting: ignore a second click.
        if (_askingExplorerRestart || !_explorerRestart.IsCompleted) return;
        _askingExplorerRestart = true;
        try
        {
            var ok = MessageBox.Show(L.T("Restart Explorer now?\n\nThe taskbar disappears for a moment, and open File Explorer windows will close."),
                "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
            // Off the UI thread: it takes seconds, and the keyboard and mouse hooks need this thread to respond.
            if (ok == MessageBoxResult.Yes) _explorerRestart = Task.Run(ExplorerRestart.Restart);
        }
        finally { _askingExplorerRestart = false; }
    }

    private void OnDisplayOrPreferenceChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { if (_trayIconTimer != null) { _trayIconTimer.Stop(); _trayIconTimer.Start(); } });

    /// <summary>
    /// Size of a notification-area icon on the primary taskbar, in physical pixels: SM_CXSMICON at the
    /// taskbar's DPI (16 at 100 %, 20 at 125 %, 24 at 150 %, 28 at 175 %, 32 at 200 %).
    /// SystemInformation.SmallIconSize is GetSystemMetrics, i.e. the system DPI fixed at sign-in, which is
    /// wrong after a scale change without signing out; Windows then stretched the 16/24 px frame into the
    /// slot, which made the icon blurry and shifted by a pixel.
    /// </summary>
    private static int TrayIconSize()
    {
        try
        {
            IntPtr bar = Native.FindWindow("Shell_TrayWnd", null);
            uint dpi = bar != IntPtr.Zero ? Native.GetDpiForWindow(bar) : 0;
            if (dpi == 0) dpi = Native.GetDpiForSystem();
            int size = Native.GetSystemMetricsForDpi(Native.SM_CXSMICON, dpi);
            if (size > 0) return size;
        }
        catch (Exception ex) { Log.Warn($"Tray icon size lookup failed: {ex.Message}"); }
        return WinForms.SystemInformation.SmallIconSize.Width;
    }

    /// <summary>
    /// Loads the frame of the embedded .ico that matches the tray size exactly (the .ico has frames for
    /// every scale from 100 % to 300 %), so the shell draws it 1:1 instead of resampling it.
    /// </summary>
    private void UpdateTrayIcon()
    {
        if (_tray == null) return;
        int size = TrayIconSize();
        if (size == _trayIconSize && _tray.Icon != null) return;

        System.Drawing.Icon? icon = null;
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/EzShell.ico"));
            using var stream = res?.Stream;
            if (stream != null) icon = new System.Drawing.Icon(stream, size, size);
        }
        catch (Exception ex) { Log.Warn($"Tray icon fallback: {ex.Message}"); }

        var old = _trayIcon;
        _trayIcon = icon;
        _trayIconSize = size;
        _tray.Icon = icon ?? System.Drawing.SystemIcons.Application;
        old?.Dispose(); // only icons we loaded; never the shared SystemIcons instance
        Log.Info($"Tray icon {size}px");
    }

    private void StopTrayIconUpdates()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayOrPreferenceChanged;
        SystemEvents.UserPreferenceChanged -= OnDisplayOrPreferenceChanged;
        _trayIconTimer?.Stop();
    }

    private void ListenForSignals()
    {
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        // Thread-pool waits instead of a dedicated blocked thread (no extra thread stack, zero CPU while idle).
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSettingsEvent,
            (_, _) => Dispatcher.BeginInvoke(() => ShowSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    private static void SignalIfExists(string name)
    {
        if (EventWaitHandle.TryOpenExisting(name, out var ev))
        {
            ev.Set();
            ev.Dispose();
        }
    }

    /// <summary>
    /// Waits (up to 8 s) until the running instance has really quit: its single-instance mutex disappears
    /// when the process exits. The installer and uninstaller rely on this so the exe isn't locked and the
    /// tweaks aren't restored while the old instance could still re-apply them.
    /// </summary>
    private static void WaitForRunningInstanceToExit()
    {
        var deadline = Environment.TickCount64 + 8000;
        while (Environment.TickCount64 < deadline)
        {
            if (!Mutex.TryOpenExisting(MutexName, out var m)) return;
            m.Dispose();
            Thread.Sleep(100);
        }
        Log.Warn("Running instance did not exit within 8 s");
    }

    /// <summary>Opens (or brings forward) the settings window, optionally on <paramref name="page"/>.</summary>
    public void ShowSettings(int? page = null)
    {
        try
        {
            if (_settingsWindow == null)
            {
                var w = new SettingsWindow(_settings);
                w.Closed += (_, _) =>
                {
                    _settingsWindow = null;
                    _settingsOpen = false;
                    // WPF makes the first window it sees Application.MainWindow (the settings window on a first
                    // run or --settings start); drop that reference too, so the closed window can be collected.
                    if (ReferenceEquals(MainWindow, w)) MainWindow = null;
                    _trimmer?.NotifyActivity();
                };
                _settingsWindow = w;
                _settingsOpen = true;
                w.Show();
            }
            if (page != null) _settingsWindow.GoToPage(page.Value);
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the settings window", ex);
            _settingsWindow = null;
            _settingsOpen = false;
            MessageBox.Show(L.F("The settings window could not open:\n\n{0}", ex.Message), "EzShell",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExitApp()
    {
        Log.Info("Exiting");
        // Let an apply / restore / Explorer restart started from the settings window finish first: its worker
        // is a background thread that Shutdown() would kill mid-way (half-written registry, no shell).
        try { SettingsWindow.WaitForWork(TimeSpan.FromSeconds(15)); } catch { }
        try { _explorerRestart.Wait(TimeSpan.FromSeconds(15)); } catch { }
        try { _settingsWindow?.CloseDiscardingChanges(); } catch (Exception ex) { Log.Error("Closing settings failed", ex); }
        _showWait?.Unregister(null);
        _updateTimer?.Stop();
        _trimmer?.Dispose();
        _startMenu?.Dispose();
        _taskbarStyler?.Dispose();
        _taskbarAutoHide?.Dispose();
        StopTrayIconUpdates();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _startMenu?.Dispose();
        _taskbarStyler?.Dispose();
        _taskbarAutoHide?.Dispose();
        StopTrayIconUpdates();
        _tray?.Dispose();
        _trayIcon?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // stay alive: the hooks must keep running or be cleanly removed
    }
}
