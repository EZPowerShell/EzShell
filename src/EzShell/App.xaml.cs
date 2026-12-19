using System.Threading;
using System.Windows;
using System.Windows.Threading;
using EzShell.Core;
using EzShell.Settings;
using EzShell.StartMenu;
using EzShell.Tweaks;
using WinForms = System.Windows.Forms;

namespace EzShell;

/// <summary>
/// Entry point. Command line:
///   (none)        run the background host (tray icon, classic Start menu, tweaks)
///   --settings    open the settings window (in the running instance if there is one)
///   --exit        ask a running instance to quit (used by the installer)
///   --restore     undo every tweak EzShell made and remove autostart, then quit (used by the uninstaller)
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\EzShell.SingleInstance";
    private const string ShowSettingsEventName = @"Local\EzShell.ShowSettings";
    private const string ExitEventName = @"Local\EzShell.Exit";

    private Mutex? _mutex;
    private EventWaitHandle? _showSettingsEvent;
    private EventWaitHandle? _exitEvent;
    private AppSettings _settings = null!;
    private StartMenuController? _startMenu;
    private TaskbarStyler? _taskbarStyler;
    private WinForms.NotifyIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private MemoryTrimmer? _trimmer;
    private RegisteredWaitHandle? _showWait, _exitWait;
    private volatile bool _settingsOpen;
    private bool _lastRunAtStartup;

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
            try
            {
                TweakEngine.RestoreAll();
                StartupRegistration.Set(false);
            }
            catch (Exception ex)
            {
                Log.Error("Restore failed", ex);
            }
            Shutdown();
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
            MessageBox.Show($"EzShell could not start:\n\n{ex.Message}\n\nDetails are in {AppSettings.DataDir}\\ezshell.log",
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

        bool firstRun = !_settings.General.FirstRunCompleted;
        if (firstRun)
        {
            // Read the current state of Windows so that nothing changes until the user picks options.
            try { TweakEngine.CaptureCurrentState(_settings); }
            catch (Exception ex) { Log.Error("CaptureCurrentState failed", ex); }
            _settings.General.FirstRunCompleted = true;
            _settings.Save();
        }

        _lastRunAtStartup = _settings.General.RunAtStartup;
        StartupRegistration.Set(_lastRunAtStartup);
        _trimmer = new MemoryTrimmer(() => _settings.General.TrimMemoryWhenIdle,
            () => _settingsOpen || _startMenu?.MenuOpen == true);
        _settings.Saved += (_, _) => OnSettingsSaved();

        if (_settings.General.ManageTweaks && !firstRun)
        {
            try { TweakEngine.ApplyAll(_settings, restartExplorerIfNeeded: false); }
            catch (Exception ex) { Log.Error("ApplyAll at startup failed", ex); }
        }

        try
        {
            _taskbarStyler = new TaskbarStyler(_settings);
            _taskbarStyler.Start();
        }
        catch (Exception ex) { Log.Error("TaskbarStyler failed to start", ex); }

        try
        {
            _startMenu = new StartMenuController(_settings);
            _startMenu.MemoryActivity += () => _trimmer?.NotifyActivity();
            _startMenu.Start();
        }
        catch (Exception ex) { Log.Error("StartMenuController failed to start", ex); }

        CreateTray();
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
        _trimmer?.NotifyActivity();
    }

    private void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Start menu", null, (_, _) => _startMenu?.Toggle());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Restart Explorer", null, (_, _) => ExplorerRestart.Restart());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit EzShell", null, (_, _) => ExitApp());

        // Load the small-icon frame from the embedded .ico at the tray's size. ExtractAssociatedIcon only
        // returns the 32 px frame, which Windows then shrinks into a blurry tray icon.
        System.Drawing.Icon icon;
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/EzShell.ico"));
            using var stream = res?.Stream;
            icon = stream != null
                ? new System.Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize)
                : System.Drawing.SystemIcons.Application;
        }
        catch (Exception ex)
        {
            Log.Warn($"Tray icon fallback: {ex.Message}");
            icon = System.Drawing.SystemIcons.Application;
        }

        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "EzShell",
            ContextMenuStrip = menu,
            Visible = _settings.General.ShowTrayIcon,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == WinForms.MouseButtons.Left) ShowSettings(); };
    }

    private void ListenForSignals()
    {
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        // Thread-pool waits instead of a dedicated blocked thread (no extra thread stack, zero CPU while idle).
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSettingsEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowSettings), null, Timeout.Infinite, executeOnlyOnce: false);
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

    public void ShowSettings()
    {
        try
        {
            if (_settingsWindow == null)
            {
                var w = new SettingsWindow(_settings);
                w.Closed += (_, _) => { _settingsWindow = null; _settingsOpen = false; _trimmer?.NotifyActivity(); };
                _settingsWindow = w;
                _settingsOpen = true;
                w.Show();
            }
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the settings window", ex);
            _settingsWindow = null;
            _settingsOpen = false;
            MessageBox.Show($"The settings window could not open:\n\n{ex.Message}", "EzShell",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExitApp()
    {
        Log.Info("Exiting");
        // Let an apply / restore / Explorer restart started from the settings window finish first: its worker
        // is a background thread that Shutdown() would kill mid-way (half-written registry, no shell).
        try { SettingsWindow.WaitForWork(TimeSpan.FromSeconds(15)); } catch { }
        try { _settingsWindow?.CloseDiscardingChanges(); } catch (Exception ex) { Log.Error("Closing settings failed", ex); }
        _showWait?.Unregister(null);
        _trimmer?.Dispose();
        _startMenu?.Dispose();
        _taskbarStyler?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _startMenu?.Dispose();
        _taskbarStyler?.Dispose();
        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // stay alive: the hooks must keep running or be cleanly removed
    }
}
