using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EzShell.Core;

public enum ThemeMode { Auto, Light, Dark }
public enum OpenTarget { ClassicMenu, WindowsStart }
public enum RightItemMode { Link, Menu, Hidden }
public enum PowerAction { ShutDown, Restart, Sleep, Hibernate, SignOut, Lock }
public enum TaskbarAppearance { Default, Transparent, Acrylic, Blur, Opaque }
/// <summary>Where the mouse wheel changes the volume: nowhere, anywhere over the taskbar, or only over the tray/clock area.</summary>
public enum WheelVolumeMode { Off, Taskbar, TrayArea }
public enum MenuSize { Compact, Normal, Large }
/// <summary>Colors of the classic menu. Modern = Windows' own light/dark theme and accent; Custom = the user's three colors.</summary>
public enum MenuSkin { Modern, Aero, Classic, Custom }

/// <summary>A user-chosen folder shown in the Start menu's right column ("Quick Launch"-style).</summary>
public sealed class CustomFolder
{
    public string Path { get; set; } = "";
    /// <summary>Display name; null/empty = the folder's own display name.</summary>
    public string? Name { get; set; }
    /// <summary>Link opens the folder; Menu shows its contents as a cascading menu; Hidden keeps it configured but not shown.</summary>
    public RightItemMode Mode { get; set; } = RightItemMode.Menu;
}

/// <summary>
/// Settings for the classic Start menu. Owned by the StartMenu feature.
/// </summary>
public sealed class StartMenuSettings
{
    /// <summary>Master switch: when false, EzShell never intercepts the Win key or Start button.</summary>
    public bool Enabled { get; set; } = true;
    public OpenTarget WinKeyOpens { get; set; } = OpenTarget.ClassicMenu;
    public OpenTarget StartButtonOpens { get; set; } = OpenTarget.ClassicMenu;
    /// <summary>Shift+Win / Shift+click opens the native Windows Start instead.</summary>
    public bool ShiftOpensWindowsStart { get; set; } = true;
    public ThemeMode Theme { get; set; } = ThemeMode.Auto;
    public bool LargeIcons { get; set; } = true;
    public bool ShowRecentPrograms { get; set; } = true;
    public int RecentProgramsCount { get; set; } = 10;
    public bool OpenSubmenusOnHover { get; set; } = true;
    public bool UseAccentColor { get; set; } = true;
    public PowerAction PowerButtonAction { get; set; } = PowerAction.ShutDown;
    /// <summary>All Programs: list folders before programs (otherwise one alphabetical list).</summary>
    public bool AllProgramsFoldersFirst { get; set; } = false;
    /// <summary>Acrylic (translucent) menu background on Windows 11 22H2+; off = solid.</summary>
    public bool UseTranslucency { get; set; } = true;
    /// <summary>Pinned items: full paths to .lnk/.exe files or "shell:AppsFolder\AUMID" strings.</summary>
    public List<string> PinnedItems { get; set; } = new();
    /// <summary>Extra folders shown in the right column, below the built-in items.</summary>
    public List<CustomFolder> CustomFolders { get; set; } = new();

    // ---- Parts of the menu that can each be switched off ----
    public bool ShowPinned { get; set; } = true;
    public bool ShowSearchBox { get; set; } = true;
    /// <summary>Search results include Settings and Control Panel pages, not only apps.</summary>
    public bool SearchIncludesSettings { get; set; } = true;
    /// <summary>Search results include files and folders from the Windows Search index.</summary>
    public bool SearchIncludesFiles { get; set; } = true;
    /// <summary>Pinned and recent programs offer the files last opened with them.</summary>
    public bool ShowRecentFiles { get; set; } = true;
    /// <summary>Newly installed programs are marked in All Programs until they are started once.</summary>
    public bool HighlightNewPrograms { get; set; } = true;
    public bool ShowAllPrograms { get; set; } = true;
    /// <summary>Account picture and name at the top of the right column.</summary>
    public bool ShowUserHeader { get; set; } = true;
    public bool ShowPowerButton { get; set; } = true;
    /// <summary>An "EzShell settings" entry at the bottom of the right column.</summary>
    public bool ShowEzShellSettingsLink { get; set; } = true;
    /// <summary>Open/close animation.</summary>
    public bool Animations { get; set; } = true;
    public MenuSize Size { get; set; } = MenuSize.Normal;
    public MenuSkin Skin { get; set; } = MenuSkin.Modern;
    /// <summary>Colors of <see cref="MenuSkin.Custom"/>, "#RRGGBB".</summary>
    public string CustomBackgroundColor { get; set; } = "#1F2A3A";
    public string CustomTextColor { get; set; } = "#FFFFFF";
    public string CustomHighlightColor { get; set; } = "#3A6EA5";
    /// <summary>Right column items by id (Documents, Pictures, Music, Videos, Downloads, Computer, Network,
    /// ControlPanel, Settings, DevicesAndPrinters, DefaultPrograms, Run, UserFolder).</summary>
    public Dictionary<string, RightItemMode> RightColumn { get; set; } = new()
    {
        ["UserFolder"] = RightItemMode.Link,
        ["Documents"] = RightItemMode.Link,
        ["Pictures"] = RightItemMode.Link,
        ["Music"] = RightItemMode.Link,
        ["Videos"] = RightItemMode.Hidden,
        ["Downloads"] = RightItemMode.Link,
        ["Computer"] = RightItemMode.Link,
        ["Network"] = RightItemMode.Hidden,
        ["ControlPanel"] = RightItemMode.Link,
        ["Settings"] = RightItemMode.Link,
        ["DevicesAndPrinters"] = RightItemMode.Link,
        ["DefaultPrograms"] = RightItemMode.Hidden,
        ["Run"] = RightItemMode.Link,
    };
}

/// <summary>Settings for EzShell's own taskbar features. Owned by the Tweaks feature.</summary>
public sealed class TaskbarSettings
{
    /// <summary>EXPERIMENTAL taskbar look; Default = EzShell leaves the taskbar as Windows draws it.</summary>
    public TaskbarAppearance Appearance { get; set; } = TaskbarAppearance.Default;
    /// <summary>ARGB hex, e.g. "#80202020", used by Transparent/Acrylic/Opaque appearance.</summary>
    public string TintColor { get; set; } = "#99202020";

    /// <summary>Mouse wheel over the taskbar changes the volume (shows Windows' own volume flyout).</summary>
    public WheelVolumeMode WheelVolume { get; set; } = WheelVolumeMode.Off;
    /// <summary>Middle-click on the taskbar's tray/clock area toggles mute. Only when WheelVolume is not Off.</summary>
    public bool MiddleClickMute { get; set; } = false;
    /// <summary>Auto-hide the taskbar only while a maximized window is in front. Off by default.</summary>
    public bool AutoHideWhenMaximized { get; set; } = false;
}

/// <summary>
/// The few File Explorer values Windows has no switch for. Windows is the source of truth: null = "leave Windows
/// alone / not read yet". The settings window reads the live values when it opens, and EzShell writes one only
/// when the user switches it there; nothing is written at startup.
/// </summary>
public sealed class ExplorerSettings
{
    /// <summary>Windows 10-style full right-click menu in File Explorer.</summary>
    public bool? ClassicContextMenu { get; set; }
    /// <summary>Hide "Home" in File Explorer's navigation pane.</summary>
    public bool? HideHomeInNavPane { get; set; }
    /// <summary>Hide "Gallery" in File Explorer's navigation pane.</summary>
    public bool? HideGalleryInNavPane { get; set; }
    /// <summary>No Bing web results in Windows Start search.</summary>
    public bool? DisableWebSearchInStart { get; set; }
    /// <summary>Classic (Windows XP/7-style icon grid) Alt+Tab.</summary>
    public bool? ClassicAltTab { get; set; }
    /// <summary>Clicking a grouped taskbar button goes straight to its last used window.</summary>
    public bool? LastActiveClick { get; set; }
}

public sealed class GeneralSettings
{
    public bool RunAtStartup { get; set; } = true;
    public bool ShowTrayIcon { get; set; } = true;
    /// <summary>Give memory back to Windows when EzShell is idle (Start menu closed).</summary>
    public bool TrimMemoryWhenIdle { get; set; } = true;
    /// <summary>Let input injected by other software (automation, remote control, test tools) open the classic menu
    /// and use the taskbar volume gestures. Off by default: injected input is normally left alone.</summary>
    public bool AcceptAutomatedInput { get; set; } = false;
    /// <summary>Look for a newer release at startup and once a day, and offer to install it.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Which releases to offer; Auto = the channel this build came from.</summary>
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Auto;
    [JsonIgnore]
    public UpdateChannel EffectiveUpdateChannel => UpdateChannel == UpdateChannel.Auto ? Updater.BuildChannel : UpdateChannel;
    public bool FirstRunCompleted { get; set; } = false;
}

public sealed class AppSettings
{
    public GeneralSettings General { get; set; } = new();
    public StartMenuSettings StartMenu { get; set; } = new();
    public TaskbarSettings Taskbar { get; set; } = new();
    public ExplorerSettings Explorer { get; set; } = new();

    [JsonIgnore]
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EzShell");

    [JsonIgnore]
    public static string FilePath => Path.Combine(DataDir, "settings.json");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Raised (on the caller's thread) after Save(). Features listen to re-apply.</summary>
    public event EventHandler? Saved;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded != null) return loaded.Normalize();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load settings; using defaults", ex);
            // Keep the unreadable file for inspection instead of silently overwriting it on the next Save().
            try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); } catch { }
        }
        // A missing or unreadable file is treated as a first run. Nothing in Windows is changed by that: the
        // Explorer values stay null until the settings window reads them from Windows.
        return new AppSettings();
    }

    /// <summary>
    /// Repairs a deserialized object: a file (hand-edited or imported) can contain "null" sections or
    /// lists, which would otherwise crash later with NullReferenceException; out-of-range numbers are
    /// clamped; and right-column items added in newer versions get their default mode, because the JSON
    /// dictionary replaces the default one wholesale.
    /// </summary>
    public AppSettings Normalize()
    {
        General ??= new();
        StartMenu ??= new();
        Taskbar ??= new();
        Explorer ??= new();
        StartMenu.CustomFolders = (StartMenu.CustomFolders ?? new())
            .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Path) && Enum.IsDefined(f.Mode))
            .GroupBy(f => f.Path.Trim().TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        if (!Enum.IsDefined(Taskbar.WheelVolume)) Taskbar.WheelVolume = WheelVolumeMode.Off;
        if (!Enum.IsDefined(StartMenu.Size)) StartMenu.Size = MenuSize.Normal;
        if (!Enum.IsDefined(Taskbar.Appearance)) Taskbar.Appearance = TaskbarAppearance.Default;
        if (!Enum.IsDefined(General.UpdateChannel)) General.UpdateChannel = UpdateChannel.Auto;

        StartMenu.PinnedItems = (StartMenu.PinnedItems ?? new())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var defaults = new StartMenuSettings().RightColumn;
        // Rebuild by hand: keys differing only in case would make the copy constructor throw (and Load would
        // then fall back to a first run), and undefined numeric enum values would make every Apply fail validation.
        var rc = StartMenu.RightColumn ?? new();
        var dict = new Dictionary<string, RightItemMode>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in rc)
            if (!string.IsNullOrWhiteSpace(k) && Enum.IsDefined(v)) dict[k] = v;
        StartMenu.RightColumn = dict;
        foreach (var (id, mode) in defaults)
            StartMenu.RightColumn.TryAdd(id, mode);
        StartMenu.RecentProgramsCount = Math.Clamp(StartMenu.RecentProgramsCount, 0, 30);

        Taskbar.TintColor = string.IsNullOrWhiteSpace(Taskbar.TintColor) ? "#99202020" : Taskbar.TintColor;
        return this;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        // Write to a temp file and swap it in, so a crash or power loss mid-write can't corrupt settings.json.
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        // Antivirus, backup and indexing tools briefly lock files they scan; File.Replace then throws
        // IOException / UnauthorizedAccessException. Retry for about a second before giving up.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null, ignoreMetadataErrors: true);
                else File.Move(tmp, FilePath);
                break;
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
        Saved?.Invoke(this, EventArgs.Empty);
    }
}
