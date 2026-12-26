using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace EzShell.Core;

public enum MenuThemeMode { Auto, Light, Dark }
/// <summary>Colours of the menu. Modern = like Windows 11 (light, dark, accent colour); Aero = Windows 7 style blue glass.</summary>
public enum MenuSkin { Modern, Aero, Classic, Custom }
public enum OpenTarget { ClassicMenu, WindowsStart }
public enum RightItemMode { Link, Menu, Hidden }
public enum PowerAction { ShutDown, Restart, Sleep, Hibernate, SignOut, Lock }
public enum TaskbarAppearance { Default, Transparent, Acrylic, Blur, Opaque }
/// <summary>Where the mouse wheel changes the volume: nowhere, anywhere over the taskbar, or only over the tray/clock area.</summary>
public enum WheelVolumeMode { Off, Taskbar, TrayArea }
public enum MenuSize { Compact, Normal, Large }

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
    public MenuThemeMode Theme { get; set; } = MenuThemeMode.Auto;
    public MenuSkin Skin { get; set; } = MenuSkin.Modern;
    /// <summary>#RRGGBB, used by <see cref="MenuSkin.Custom"/> only.</summary>
    public string CustomBackgroundColor { get; set; } = "#1F2A3A";
    public string CustomTextColor { get; set; } = "#FFFFFF";
    public string CustomHighlightColor { get; set; } = "#3A6EA5";
    /// <summary>#RRGGBB (the # can be missing).</summary>
    public static bool IsValidColor(string? text) => text != null && Regex.IsMatch(text.Trim(), "^#?[0-9A-Fa-f]{6}$");

    public bool LargeIcons { get; set; } = true;
    public bool ShowRecentPrograms { get; set; } = true;
    public int RecentProgramsCount { get; set; } = 10;
    /// <summary>Pinned and recent programs list the files last opened with them.</summary>
    public bool ShowRecentFiles { get; set; } = true;
    /// <summary>Newly installed programs are marked in All Programs until they are started once.</summary>
    public bool HighlightNewPrograms { get; set; } = true;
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
    /// <summary>Commands, paths and addresses typed in the search box can be run or opened.</summary>
    public bool SearchRunsCommands { get; set; } = true;
    public bool ShowAllPrograms { get; set; } = true;
    /// <summary>Account picture and name at the top of the right column.</summary>
    public bool ShowUserHeader { get; set; } = true;
    public bool ShowPowerButton { get; set; } = true;
    /// <summary>An "EzShell settings" entry at the bottom of the right column.</summary>
    public bool ShowEzShellSettingsLink { get; set; } = true;
    /// <summary>Open/close animation.</summary>
    public bool Animations { get; set; } = true;
    public MenuSize Size { get; set; } = MenuSize.Normal;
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
    /// <summary>#RRGGBB or #AARRGGBB (the # can be missing).</summary>
    public static bool IsValidTint(string? text) =>
        text != null && Regex.IsMatch(text.Trim(), "^#?([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");

    /// <summary>Mouse wheel over the taskbar changes the volume (shows Windows' own volume flyout).</summary>
    public WheelVolumeMode WheelVolume { get; set; } = WheelVolumeMode.Off;
    /// <summary>Middle-click on the taskbar's tray/clock area toggles mute. Only when WheelVolume is not Off.</summary>
    public bool MiddleClickMute { get; set; } = false;
    /// <summary>
    /// Hides the taskbar only while a window is maximized, by switching Windows' own auto-hide option on and off (the
    /// one Windows value EzShell changes without a click, see TaskbarAutoHide).
    /// </summary>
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
    /// <summary>Clicking the taskbar button of a program with several windows opens the last used one.</summary>
    public bool? LastActiveClick { get; set; }
}

public sealed class GeneralSettings
{
    /// <summary>A code from <see cref="L.Available"/>; empty = the language Windows is shown in.</summary>
    public string Language { get; set; } = "";
    public bool RunAtStartup { get; set; } = true;
    public bool ShowTrayIcon { get; set; } = true;
    /// <summary>Give memory back to Windows when EzShell is idle (Start menu closed).</summary>
    public bool TrimMemoryWhenIdle { get; set; } = true;
    /// <summary>Let input injected by other software (automation, remote control, test tools) open the classic menu
    /// and use the taskbar volume gestures. Off by default: injected input is normally left alone.</summary>
    public bool AcceptAutomatedInput { get; set; } = false;
    /// <summary>Look for a newer release at startup and once a day, and offer to install it.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Which releases to offer; Auto = whatever suits the build that is running.</summary>
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Auto;
    public bool FirstRunCompleted { get; set; } = false;
}

public sealed class AppSettings
{
    public GeneralSettings General { get; set; } = new();
    public StartMenuSettings StartMenu { get; set; } = new();
    public TaskbarSettings Taskbar { get; set; } = new();
    public ExplorerSettings Explorer { get; set; } = new();

    [JsonIgnore]
    // Internal setter: only the tests use it, to work in a temporary folder instead of the real one.
    public static string DataDir { get; internal set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EzShell");

    [JsonIgnore]
    public static string FilePath => Path.Combine(DataDir, "settings.json");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true, // for files edited by hand
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Raised (on the caller's thread) after Save(). Features listen to re-apply.</summary>
    public event EventHandler? Saved;

    /// <summary>
    /// The settings file is there but another program kept it locked, so these are the defaults (or it was damaged
    /// and couldn't be copied first). It may well be fine: Save() refuses to replace it, and nothing may treat this
    /// as a first run.
    /// </summary>
    [JsonIgnore]
    public bool FileWasLocked { get; private set; }

    public static AppSettings Load()
    {
        List<string> dropped;
        AppSettings? loaded;
        AppSettings? Read() => Parse(SafeFile.Read(FilePath, seconds: 5), dropped = new());
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            // Worth a wait: the alternative is a whole session without the user's settings.
            loaded = Read();
            // Not complete: perhaps another program (a sync or backup tool) is just writing it.
            for (int i = 0; loaded == null && i < 10; i++)
            {
                Thread.Sleep(100);
                loaded = Read();
            }
        }
        catch (Exception ex)
        {
            Log.Error("settings.json couldn't be opened; using defaults until EzShell is started again", ex);
            // The user may have switched update checks off: with this unknown, none.
            return new AppSettings { FileWasLocked = true, General = { CheckForUpdates = false } };
        }
        if (loaded != null && dropped.Count == 0) return loaded;
        Log.Error(loaded == null ? "settings.json is damaged; using defaults"
            : "settings.json has values this version can't use; using the default for " + string.Join(", ", dropped));
        // Starting over like a first run changes nothing in Windows: the Explorer values stay null until the
        // settings window reads them from Windows.
        loaded ??= new AppSettings();
        // Keep the original for inspection: the next Save() replaces it. So without a copy there is no saving.
        try
        {
            SafeFile.Retry(1, () => { File.Copy(FilePath, FilePath + ".bad", overwrite: true); return true; });
        }
        catch (Exception ex)
        {
            Log.Error("settings.json couldn't be copied, so it stays as it is until EzShell is started again", ex);
            loaded.FileWasLocked = true;
        }
        return loaded;
    }

    /// <summary>
    /// Reads settings text. A value that can't be used (a name from a newer version, text where a number belongs)
    /// costs only itself: it's left out, so it gets its default, and its path is added to <paramref name="dropped"/>.
    /// Null when the text isn't a JSON object at all.
    /// </summary>
    public static AppSettings? Parse(string json, List<string> dropped)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)?.Normalize(); }
        catch (JsonException) { } // rare: find out what is wrong below
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return null;
            while (true)
            {
                try { return root.Deserialize<AppSettings>(JsonOptions)?.Normalize(); }
                catch (JsonException ex) when (ex.Path != null && RemoveAt(root, ex.Path))
                {
                    dropped.Add(ex.Path);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Warn("Reading settings failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>Removes the value a JsonException.Path points at, for example $.StartMenu.CustomFolders[0].Mode.</summary>
    private static bool RemoveAt(JsonNode root, string path)
    {
        var steps = Regex.Matches(path, @"\.(?<name>[^.\[\]]+)|\['(?<name>.*?)'\]|\[(?<index>\d+)\]");
        JsonNode? node = root;
        for (int i = 0; i < steps.Count; i++)
        {
            bool last = i == steps.Count - 1;
            if (node is JsonArray array && int.TryParse(steps[i].Groups["index"].Value, out int index) && index < array.Count)
            {
                if (last) { array.RemoveAt(index); return true; }
                node = array[index];
            }
            else if (node is JsonObject obj && steps[i].Groups["name"] is { Success: true } name)
            {
                if (last) return obj.Remove(name.Value);
                node = obj[name.Value];
            }
            else return false;
        }
        return false;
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
            .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Path))
            .GroupBy(f => f.Path.Trim().TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        // An unknown number costs the folder its mode, not the user the folder (as an unknown name does, see Parse).
        foreach (var folder in StartMenu.CustomFolders)
            if (!Enum.IsDefined(folder.Mode)) folder.Mode = new CustomFolder().Mode;
        // A number in the file can be any enum value. The settings window refuses to save while one is unknown.
        if (!Enum.IsDefined(StartMenu.WinKeyOpens)) StartMenu.WinKeyOpens = OpenTarget.ClassicMenu;
        if (!Enum.IsDefined(StartMenu.StartButtonOpens)) StartMenu.StartButtonOpens = OpenTarget.ClassicMenu;
        if (!Enum.IsDefined(StartMenu.Theme)) StartMenu.Theme = MenuThemeMode.Auto;
        if (!Enum.IsDefined(StartMenu.Skin)) StartMenu.Skin = MenuSkin.Modern;
        var menu = new StartMenuSettings();
        if (!StartMenuSettings.IsValidColor(StartMenu.CustomBackgroundColor)) StartMenu.CustomBackgroundColor = menu.CustomBackgroundColor;
        if (!StartMenuSettings.IsValidColor(StartMenu.CustomTextColor)) StartMenu.CustomTextColor = menu.CustomTextColor;
        if (!StartMenuSettings.IsValidColor(StartMenu.CustomHighlightColor)) StartMenu.CustomHighlightColor = menu.CustomHighlightColor;
        if (!Enum.IsDefined(StartMenu.PowerButtonAction)) StartMenu.PowerButtonAction = PowerAction.ShutDown;
        if (!Enum.IsDefined(Taskbar.WheelVolume)) Taskbar.WheelVolume = WheelVolumeMode.Off;
        if (!Enum.IsDefined(StartMenu.Size)) StartMenu.Size = MenuSize.Normal;
        if (!L.Available.Any(l => l.Code == General.Language)) General.Language = "";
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

        if (!TaskbarSettings.IsValidTint(Taskbar.TintColor)) Taskbar.TintColor = new TaskbarSettings().TintColor;
        return this;
    }

    /// <summary>Throws when the file can't be written.</summary>
    public void Save()
    {
        if (FileWasLocked)
            throw new IOException(L.T("EzShell couldn't read its settings file when it started. Exit EzShell and start it again to get your settings back."));
        SafeFile.Write(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        Saved?.Invoke(this, EventArgs.Empty);
    }
}
