using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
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
///   --exit        ask a running instance to quit (used by the installer)
///   --restore     undo every tweak EzShell made and remove autostart, then quit (used by the uninstaller)
///   --after-failure  (internal) started by a copy that lost its graphics connection and is closing
/// Exit code of --exit and --restore: 0 = done, anything else = not done (for example, still running).
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\EzShell.SingleInstance";
    private const string ShowSettingsEventName = @"Local\EzShell.ShowSettings";
    private const string ExitEventName = @"Local\EzShell.Exit";
    private const string HandoverEventName = @"Local\EzShell.Handover";
    private const string AfterFailureArg = "--after-failure";

    /// <summary>How long exiting waits for work that must not be cut in half (applying settings, restarting Explorer).</summary>
    private static readonly TimeSpan WorkWait = TimeSpan.FromSeconds(15);
    /// <summary>How long --exit and --restore wait for the running copy: both waits above plus removing the hooks.</summary>
    private static readonly TimeSpan ExitWait = 2 * WorkWait + TimeSpan.FromSeconds(10);
    /// <summary>How long a copy may take from its start until it is known to be running.</summary>
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(10);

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
    private Task _explorerRestart = Task.CompletedTask;
    private bool _exiting;
    private bool _startedAfterFailure;
    private bool _restarting;
    private readonly long _startTick = Environment.TickCount64;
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

        // An exception that leaves this method is swallowed by OnDispatcherUnhandledException, and the process would
        // stay behind with nothing to see: end it instead.
        try { Start(e.Args.Select(a => a.ToLowerInvariant()).ToArray()); }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            EndProcess(1);
        }
    }

    private void Start(string[] args)
    {
        // Programs started from the menu inherit both. The install folder as current directory would keep an update
        // or uninstall from removing it for as long as such a program runs.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        catch (Exception ex) { Log.Warn("Leaving the install folder failed: " + ex.Message); }
        ShellEnvironment.Refresh();

        if (args.Contains("--exit"))
        {
            EndProcess(WaitForRunningInstanceToExit() ? 0 : 1);
            return;
        }

        // Not after a failure: the copy before this one has been through it, and the new one would not know that it may
        // not restart again.
        _startedAfterFailure = args.Contains(AfterFailureArg);
        if (!args.Contains("--restore") && !_startedAfterFailure && HandOverToNormalCopy(args.Contains("--settings")))
        {
            EndProcess(0);
            return;
        }

        // Before anything reads %AppData%\EzShell (including --restore, which needs the tweak backup).
        LegacyMigration.Run();

        if (args.Contains("--restore"))
        {
            bool stopped = WaitForRunningInstanceToExit();
            bool restored = false;
            try
            {
                bool taskbar = TaskbarAutoHide.RestoreIfNeeded(); // first: RestoreAll may restart Explorer, which reads this option
                restored = TweakEngine.RestoreAll().Complete && taskbar;
                StartupRegistration.Set(false);
            }
            catch (Exception ex)
            {
                Log.Error("Restore failed", ex);
            }
            EndProcess(stopped && restored ? 0 : 1); // the uninstaller tells the user when it isn't 0
            return;
        }

        bool createdNew;
        try
        {
            // The events first: whoever sees the mutex can then signal this copy, even while it is still starting.
            _showSettingsEvent = CreateEvent(ShowSettingsEventName, out _);
            _exitEvent = CreateEvent(ExitEventName, out _);
            _mutex = CreateMutex(out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            createdNew = false; // they belong to a copy with other rights
        }
        if (!createdNew)
        {
            // Another instance is running: ask it to show settings and leave.
            if (!SignalIfExists(ShowSettingsEventName))
            {
                L.Init(null);
                MessageBox.Show(L.T("EzShell is already running as administrator. To open its settings, click its icon next to the clock."),
                    "EzShell", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            EndProcess(0);
            return;
        }

        bool showSettings;
        try
        {
            showSettings = StartHost(args);
        }
        catch (Exception ex)
        {
            Log.Error("Fatal error during startup", ex);
            RemoveHooks();
            ShowLastMessage(L.F("EzShell could not start:\n\n{0}\n\nDetails are in {1}", ex.Message, AppSettings.DataDir + "\\ezshell.log"));
            ExitApp(1);
            return;
        }
        // Outside the try: a broken settings window must not take the Start menu and tray down with it.
        if (showSettings) ShowSettings();
    }

    /// <summary>Starts the background host. Returns true when the settings window should open.</summary>
    private bool StartHost(string[] args)
    {
        Log.Info($"EzShell {Updater.CurrentVersion} starting on {SystemInfo.Describe()}");
        _settings = AppSettings.Load();
        L.Init(_settings.General.Language); // before anything that shows text

        // Locked settings are the defaults, not this user's choices: no first-run welcome, and autostart stays as it is.
        bool locked = _settings.FileWasLocked;
        bool firstRun = !locked && !_settings.General.FirstRunCompleted;
        if (firstRun)
        {
            // Nothing in Windows is changed at startup: the settings window reads Windows' own values when it
            // opens, and EzShell writes a Windows value only when the user switches it there.
            _settings.General.FirstRunCompleted = true;
            // A settings file that can't be written (folder protected, disk full) is no reason not to start: the
            // welcome then shows again at the next start.
            try { _settings.Save(); }
            catch (Exception ex) { Log.Error("Saving the settings on the first run failed", ex); }
        }

        _lastRunAtStartup = _settings.General.RunAtStartup;
        if (_lastRunAtStartup && !locked) StartupRegistration.Repair();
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
        if (locked && _tray is { Visible: true })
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
        var channel = _settings.General.UpdateChannel;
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
        _lastUpdateChannel = _settings.General.UpdateChannel;
        _lastCheckForUpdates = _settings.General.CheckForUpdates;
        Updater.StateChanged += () => Dispatcher.BeginInvoke(UpdateTrayUpdateItem);
        _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstUpdateCheck };
        int failures = 0;
        bool first = true;
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = Updater.NextCheckIn(0); // before the check: it can take longer than the first interval
            if (first && await Task.Run(Updater.FinishLastUpdate) is { } version) TellUpdateFailed(version);
            first = false;
            if (!_settings.General.CheckForUpdates) return;
            await CheckForUpdatesAsync(notify: true);
            failures = Updater.Status == UpdateStatus.Failed ? failures + 1 : 0;
            _updateTimer.Interval = Updater.NextCheckIn(failures);
        };
        _updateTimer.Start();
    }

    /// <summary>The last update closed EzShell but didn't get installed, and the installer started this copy again.</summary>
    private void TellUpdateFailed(string version)
    {
        _notifiedVersion = version; // don't announce the same one again right away
        if (_tray is not { Visible: true }) return;
        _balloonIsUpdate = false;
        _tray.ShowBalloonTip(10_000, L.T("EzShell couldn't update"),
            L.F("EzShell {0} wasn't installed, so you still have {1}. Click here to try again.", version, Updater.CurrentVersion), WinForms.ToolTipIcon.Warning);
    }

    /// <summary>Checks for an update; with <paramref name="notify"/>, a tray balloon announces a newer one (once per version).</summary>
    public async Task CheckForUpdatesAsync(bool notify)
    {
        var found = await Updater.CheckAsync(_settings.General.UpdateChannel);
        if (!notify || found is null or { IsOlder: true } || found.Version == _notifiedVersion || _tray is not { Visible: true }) return;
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
        bool started = await Updater.DownloadAndInstallAsync(info, _settings.General.UpdateChannel);
        if (!started && _tray is { Visible: true })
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
        if (info != null) _updateMenuItem.Text = info.IsOlder ? L.F("Install EzShell {0} (older)", info.Version) : L.F("Install EzShell {0}", info.Version);
    }

    private void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(L.T("Open Start menu"), null, (_, _) => _startMenu?.Toggle());
        menu.Items.Add(L.T("Settings…"), null, (_, _) => ShowSettings());
        menu.Items.Add(L.T("Restart Explorer"), null, (_, _) => AskToRestartExplorer());
        _updateMenuItem = new WinForms.ToolStripMenuItem(L.T("Install update"), null, (_, _) => _ = InstallUpdateAsync()) { Visible = false };
        menu.Items.Add(_updateMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(L.T("Exit EzShell"), null, (_, _) => ExitApp(0));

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

    private bool _askingToRestartExplorer;

    private void AskToRestartExplorer()
    {
        // The tray menu still works while the question is open or Explorer is restarting: ignore a second click.
        if (_askingToRestartExplorer || !_explorerRestart.IsCompleted) return;
        _askingToRestartExplorer = true;
        try
        {
            var answer = MessageBox.Show(L.T("Restart Explorer now?\n\nThe taskbar disappears for a moment, and open File Explorer windows will close."),
                "EzShell", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) RestartExplorer();
        }
        finally { _askingToRestartExplorer = false; }
    }

    /// <summary>Not on the UI thread: it takes seconds, and the menu and the tray icon would freeze meanwhile.</summary>
    private void RestartExplorer()
    {
        _explorerRestart = Task.Run(() =>
        {
            ShellEnvironment.Refresh(); // Explorer may be started from here and then passes our variables on
            ExplorerRestart.Restart();
        });
    }

    /// <summary>Acts on signals from other copies, including one that came while this copy was starting.</summary>
    private void ListenForSignals()
    {
        // Thread-pool waits instead of a dedicated blocked thread (no extra thread stack, zero CPU while idle).
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSettingsEvent!,
            (_, _) => Dispatcher.BeginInvoke(() => ShowSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent!,
            (_, _) => Dispatcher.BeginInvoke(() => ExitApp(0)), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    // By default only programs with the same rights could signal a copy that runs as administrator. Any program the
    // user signed in at this PC runs may: all it can do is open the settings window or quit EzShell.
    private static readonly SecurityIdentifier SignedInUsers = new(WellKnownSidType.InteractiveSid, null);

    private static EventWaitHandle CreateEvent(string name, out bool createdNew)
    {
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(SignedInUsers, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out createdNew, security);
    }

    private static Mutex CreateMutex(out bool createdNew)
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, MutexRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(SignedInUsers, MutexRights.Modify | MutexRights.Synchronize, AccessControlType.Allow));
        return MutexAcl.Create(true, MutexName, out createdNew, security);
    }

    /// <summary>Signals a running copy, if there is one. False when it has other rights and doesn't let us.</summary>
    private static bool SignalIfExists(string name)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var ev))
            {
                ev.Set();
                ev.Dispose();
            }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            Log.Warn("The running copy has other rights (run as administrator?) and can't be signalled");
            return false;
        }
    }

    private static bool IsInstanceRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Waits (up to <see cref="ExitWait"/>) until the running instance has really quit: its single-instance mutex
    /// disappears when the process exits. The installer and uninstaller rely on this so the exe isn't locked and the
    /// tweaks aren't restored while the old instance could still re-apply them. False when it is still running.
    /// </summary>
    private static bool WaitForRunningInstanceToExit()
    {
        long start = Environment.TickCount64;
        while (true)
        {
            long waited = Environment.TickCount64 - start;
            // Every time: a copy that has only just started may not have had its exit event yet. Also without a mutex:
            // a copy that closes after a graphics failure has released it and may still show a message.
            bool signalled = SignalIfExists(ExitEventName);
            if (IsInstanceRunning())
            {
                if (!signalled) return false;
                if (waited > ExitWait.TotalMilliseconds)
                {
                    Log.Warn($"Running instance did not exit within {ExitWait.TotalSeconds:0} s");
                    return false;
                }
            }
            // No mutex, but another process: one that is about to take it, or one that is just ending. Not for long,
            // because it can also be a second --exit that waits for us.
            else if (waited > StartWait.TotalMilliseconds || !OtherCopyExists()) return true;
            Thread.Sleep(100);
        }
    }

    private static bool OtherCopyExists()
    {
        bool found = false;
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(me.ProcessName))
        {
            try { found |= p.Id != me.Id && p.SessionId == me.SessionId; }
            catch { } // gone meanwhile
            finally { p.Dispose(); }
        }
        return found;
    }

    /// <summary>
    /// Started as administrator (by an installer run that way, or "Run as administrator"), everything opened from the
    /// menu would get administrator rights without asking. Starts a copy with normal rights through Explorer, which
    /// has them, and returns true once that copy runs. When that doesn't work this copy carries on: better than no
    /// Start menu. With UAC off, or signed in as the built-in Administrator, there are no lower rights to go to.
    /// </summary>
    private static bool HandOverToNormalCopy(bool showSettings)
    {
        if (!IsElevatedThroughUac() || IsInstanceRunning()) return false;
        IntPtr taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero) return false; // no Explorer to ask: this would start one as administrator
        if (IsElevated(taskbar) == true) return false; // Explorer has administrator rights itself: it can't give lower ones
        using var handover = CreateEvent(HandoverEventName, out bool first);
        try
        {
            // Only the first of several copies asks Explorer; the others wait for the same new copy. One of them can be
            // that new copy, when Explorer's rights couldn't be read and it has administrator rights after all: then
            // the first copy stops waiting before this one does, and carries on.
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (first) using (Process.Start(new ProcessStartInfo(explorer, $"\"{Environment.ProcessPath}\"") { UseShellExecute = false })) { }
            for (long start = Environment.TickCount64; Environment.TickCount64 - start < StartWait.TotalMilliseconds;)
            {
                Thread.Sleep(100);
                if (!IsInstanceRunning()) continue;
                Log.Info("Started as administrator; a copy with normal rights has taken over");
                if (showSettings) SignalIfExists(ShowSettingsEventName);
                return true;
            }
            Log.Warn("Started as administrator, and no copy with normal rights appeared; carrying on as administrator");
        }
        catch (Exception ex) { Log.Error("Starting a copy with normal rights failed; carrying on as administrator", ex); }
        return false;
    }

    private static bool IsElevatedThroughUac() =>
        ReadToken(Native.GetCurrentProcess(), Native.TokenElevationType) == Native.TokenElevationTypeFull;

    /// <summary>Whether the program a window belongs to runs as administrator; null when that can't be read.</summary>
    private static bool? IsElevated(IntPtr window)
    {
        Native.GetWindowThreadProcessId(window, out uint pid);
        IntPtr process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;
        try { return ReadToken(process, Native.TokenElevation) is { } elevated ? elevated != 0 : null; }
        finally { Native.CloseHandle(process); }
    }

    private static int? ReadToken(IntPtr process, int what)
    {
        if (!Native.OpenProcessToken(process, Native.TOKEN_QUERY, out IntPtr token)) return null;
        try { return Native.GetTokenInformation(token, what, out int value, sizeof(int), out _) ? value : null; }
        finally { Native.CloseHandle(token); }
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

    /// <summary>Exits as usual and starts a new copy, which opens the settings window again.</summary>
    public void Restart()
    {
        if (_exiting) return;
        _restarting = true;
        ExitApp(0);
    }

    private void ExitApp(int exitCode)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("Exiting");
        try
        {
            RemoveHooks(); // first: WaitForWork can block this thread for half a minute, and the Win key would do nothing
            WaitForWork();
            try { _settingsWindow?.CloseDiscardingChanges(); } catch (Exception ex) { Log.Error("Closing settings failed", ex); }
            _showWait?.Unregister(null);
            _updateTimer?.Stop();
            _trimmer?.Dispose();
            _taskbarStyler?.Dispose();
            _taskbarAutoHide?.Dispose();
            StopTrayIconUpdates();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        }
        catch (Exception ex) { Log.Error("Cleaning up failed", ex); }
        if (_restarting) StartNewCopy();
        EndProcess(exitCode);
    }

    private void StartNewCopy()
    {
        try
        {
            // The new copy must find neither the mutex nor a listener, or it would hand over to this one and leave.
            _exitWait?.Unregister(null);
            _mutex?.Dispose();
            _mutex = null;
            using (Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--settings") { UseShellExecute = false })) { }
        }
        catch (Exception ex)
        {
            Log.Error("Restarting EzShell failed", ex);
            ShowLastMessage(L.F("EzShell could not start:\n\n{0}\n\nDetails are in {1}", ex.Message, AppSettings.DataDir + "\\ezshell.log"));
        }
    }

    /// <summary>From here on the Win key and the Start button open Windows' own Start.</summary>
    private void RemoveHooks()
    {
        try { _startMenu?.Dispose(); } catch (Exception ex) { Log.Error("Closing the Start menu failed", ex); }
    }

    /// <summary>
    /// A message before the process ends. --exit ends it without waiting for a click on OK: the installer can't
    /// replace or remove the program while it runs.
    /// </summary>
    private void ShowLastMessage(string text)
    {
        _exitWait?.Unregister(null);
        if (_exitEvent != null)
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => Environment.Exit(1), null, Timeout.Infinite, executeOnlyOnce: true);
        Native.MessageBox(IntPtr.Zero, text, "EzShell", Native.MB_ICONWARNING | Native.MB_SETFOREGROUND);
    }

    /// <summary>
    /// Shutdown() can throw before it does anything (WPF loads more of itself there, which fails when the program's
    /// files are already gone); the process would then stay behind with nothing to see.
    /// </summary>
    private void EndProcess(int exitCode)
    {
        try { Shutdown(exitCode); }
        catch (Exception ex)
        {
            Log.Error("Normal shutdown failed", ex);
            Environment.Exit(exitCode);
        }
    }

    /// <summary>
    /// Lets an apply / restore / Explorer restart finish: its worker is a background thread that the end of the
    /// process would kill mid-way (half-written registry, no shell).
    /// </summary>
    private void WaitForWork()
    {
        try { SettingsWindow.WaitForWork(WorkWait); } catch { }
        try { _explorerRestart.Wait(WorkWait); } catch { }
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
        if (IsRenderThreadFailure(e.Exception)) RestartAfterRenderFailure();
    }

    /// <summary>
    /// WPF's render thread has died (graphics driver crash, out of video memory). That is final for the process: its
    /// windows stay blank, and the Win key would open a menu nobody can see. WPF reports it once from
    /// NotifyPartitionIsZombie, with a different exception type for each cause; later calls fail with
    /// UCEERR_RENDERTHREADFAILURE.
    /// </summary>
    internal static bool IsRenderThreadFailure(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex.HResult == unchecked((int)0x88980406) || ex.StackTrace?.Contains("NotifyPartitionIsZombie") == true) return true;
        return false;
    }

    /// <summary>One restart, then only if this copy has worked for a while: a driver that keeps failing must not cause a loop.</summary>
    internal static bool MayRestartAfterFailure(bool startedAfterFailure, TimeSpan uptime) =>
        !startedAfterFailure || uptime > TimeSpan.FromMinutes(10);

    private void RestartAfterRenderFailure()
    {
        if (_exiting) return;
        _exiting = true;
        bool restart = MayRestartAfterFailure(_startedAfterFailure, TimeSpan.FromMilliseconds(Environment.TickCount64 - _startTick));
        Log.Warn("The graphics connection is lost for good; " + (restart ? "restarting EzShell" : "closing EzShell (it was restarted for this only recently)"));
        void Try(Action action)
        {
            try { action(); } catch (Exception ex) { Log.Error("Cleaning up failed", ex); }
        }
        RemoveHooks(); // first: Windows' own Start works again, whatever happens below
        Try(() => _taskbarStyler?.Dispose());
        Try(() => _taskbarAutoHide?.Dispose());
        Try(() => _tray?.Dispose());
        Try(WaitForWork);
        Try(() => _settingsWindow?.CloseDiscardingChanges()); // saves an edit still waiting for the save timer
        // The new copy must find neither the mutex nor a listener.
        Try(() => { _showWait?.Unregister(null); _exitWait?.Unregister(null); });
        Try(() => { _mutex?.Dispose(); _mutex = null; });
        if (restart)
            Try(() => { using (Process.Start(new ProcessStartInfo(Environment.ProcessPath!, AfterFailureArg) { UseShellExecute = false })) { } });
        else
            Try(() => ShowLastMessage(L.T("EzShell closed because Windows reported a problem with the graphics driver twice in a short time.\n\n"
                + "The Windows Start menu works as usual. You can start EzShell again from there.")));
        Environment.Exit(1); // not Shutdown(): it would work through WPF windows that can no longer draw
    }
}
