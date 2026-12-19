using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.Tweaks;

/// <summary>Which GeneralSettings.Manage* switch governs a tweak (theme/dark-mode and Windows-Start tweaks count as Explorer).</summary>
public enum TweakCategory { Taskbar, Explorer, Extras }

public sealed record TweakFailure(string Id, string Name, string Message);

public sealed class ApplyResult
{
    public bool NeedsRestart { get; set; }
    public List<string> Changed { get; } = new();
    public List<TweakFailure> Failures { get; } = new();
    /// <summary>Tweaks Windows refused to write (access denied): see <see cref="TweakEngine.AdoptRefused"/>.</summary>
    public List<string> Refused { get; } = new();
}

internal sealed class Tweak
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required TweakCategory Category { get; init; }
    /// <summary>Registry values this tweak may touch that Ops can't reveal without reading the registry (for RestoreCategory).</summary>
    public (string Key, string Name)[]? Also { get; init; }
    public bool NeedsRestart { get; init; }
    /// <summary>Desired registry state for the given settings.</summary>
    public required Func<AppSettings, List<Op>> Ops { get; init; }
    /// <summary>Reads the current Windows state into the settings.</summary>
    public Action<AppSettings>? Capture { get; init; }
    /// <summary>Applies the change live (runs after the registry writes).</summary>
    public Action<AppSettings>? Live { get; init; }
}

public static class TweakEngine
{
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string StuckRects = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3";
    private const string CabinetState = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState";
    private const string ClassicMenuRoot = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string CdmKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string EngagementKey = @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string OneDriveToast = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\Microsoft.SkyDrive.Desktop";
    private const string AccountNotifKey = @"Software\Microsoft\Windows\CurrentVersion\SystemSettings\AccountNotifications";
    private const string PinnedValue = "System.IsPinnedToNameSpaceTree";

    private static readonly object Gate = new();

    // ---- Taskbar alignment changed outside EzShell ----------------------------------------------------
    // EzShell remembers the TaskbarAl value it last wrote (or saw) in a small file. If Windows has a different
    // value, someone else changed it (Windows Settings, a script) and EzShell adopts it into its settings
    // instead of reverting the user's choice on the next ApplyAll (startup, or any change in EzShell's
    // settings window). Without the marker (first run of this version) nothing is adopted.
    private static string AlignMarkerPath => System.IO.Path.Combine(AppSettings.DataDir, "taskbar-alignment.applied");
    private static TaskbarAlignment? s_pendingAdoption;

    /// <summary>
    /// Raised (any thread) when EzShell took the taskbar alignment from Windows because it was changed outside
    /// EzShell. The owner of the live settings should call <see cref="TakePendingAlignment"/> on its thread and save.
    /// </summary>
    public static event Action? ExternalAlignmentAdopted;

    /// <summary>The alignment adopted from Windows that the live settings still need to store, or null. Clears it.</summary>
    public static TaskbarAlignment? TakePendingAlignment()
    {
        lock (Gate)
        {
            var a = s_pendingAdoption;
            s_pendingAdoption = null;
            return a;
        }
    }

    /// <summary>
    /// Called when TaskbarAl changed (any thread): if EzShell manages the taskbar and the change was not EzShell's
    /// own, remembers it for the live settings and raises <see cref="ExternalAlignmentAdopted"/>.
    /// </summary>
    public static void CheckExternalAlignment(AppSettings settings)
    {
        if (!CategoryEnabled(settings, TweakCategory.Taskbar)) return;
        TaskbarAlignment? a;
        lock (Gate) a = TakeExternalAlignmentLocked();
        if (a != null) RaiseAdopted();
    }

    private static TaskbarAlignment? TakeExternalAlignmentLocked()
    {
        int cur = RegIo.GetDword(Adv, "TaskbarAl") ?? 1;
        int? mark = ReadAlignMarker();
        if (mark == null || mark == cur) return null;
        WriteAlignMarker(cur);
        var a = cur == 0 ? TaskbarAlignment.Left : TaskbarAlignment.Center;
        s_pendingAdoption = a;
        Log.Info($"Taskbar alignment was changed outside EzShell (now {a}); EzShell's setting follows it");
        return a;
    }

    private static void RaiseAdopted()
    {
        try { ExternalAlignmentAdopted?.Invoke(); }
        catch (Exception ex) { Log.Error("Alignment adoption handler failed", ex); }
    }

    private static int? ReadAlignMarker()
    {
        try
        {
            var p = AlignMarkerPath;
            if (System.IO.File.Exists(p) && int.TryParse(System.IO.File.ReadAllText(p).Trim(), out int v)) return v;
        }
        catch (Exception ex) { Log.Warn($"Reading the alignment marker failed: {ex.Message}"); }
        return null;
    }

    private static void WriteAlignMarker(int value)
    {
        try
        {
            if (ReadAlignMarker() == value) return;
            System.IO.Directory.CreateDirectory(AppSettings.DataDir);
            System.IO.File.WriteAllText(AlignMarkerPath, value.ToString());
        }
        catch (Exception ex) { Log.Warn($"Writing the alignment marker failed: {ex.Message}"); }
    }

    private static int B(bool v) => v ? 1 : 0;

    private static List<Op> One(Op op) => new() { op };

    /// <summary>A DWORD op for a nullable setting; null means "unmanaged" so no op is produced.</summary>
    private static List<Op> OptBool(string key, string name, bool? v, bool invert = false) =>
        v is bool b ? One(Op.Dword(key, name, B(b ^ invert))) : new List<Op>();

    private static Op Pinned(string clsid, bool hide) =>
        hide ? Op.Dword(clsid, PinnedValue, 0) : Op.Delete(clsid, PinnedValue);

    /// <summary>
    /// DWORD ops for a "disable" group: true writes 0 (disabled); false reverts only values EzShell itself set
    /// (writing 1 would re-enable things the user had turned off on their own); null = unmanaged.
    /// </summary>
    private static List<Op> Group(bool? disable, params (string Key, string Name)[] values) =>
        disable is bool d ? values.Select(v => d ? Op.Dword(v.Key, v.Name, 0) : Op.Revert(v.Key, v.Name)).ToList() : new List<Op>();

    /// <summary>A group counts as disabled only if every value is present and 0.</summary>
    private static bool AllZero(params (string Key, string Name)[] values) =>
        values.All(v => RegIo.GetDword(v.Key, v.Name) == 0);

    private static Tweak Cleanup(string id, string name, Func<AppSettings, bool?> get, Action<AppSettings, bool> set,
        bool restart, params (string Key, string Name)[] values) => new()
    {
        Id = id, Name = name, Category = TweakCategory.Extras, NeedsRestart = restart,
        Ops = s => Group(get(s), values),
        Capture = s => set(s, AllZero(values)),
    };

    private static bool OneDriveInstalledForUser() => RegIo.TryRead(RunKey, "OneDrive", out _, out _);

    private static byte[] StartupApprovedData(bool disabled)
    {
        var b = new byte[12];
        b[0] = (byte)(disabled ? 0x03 : 0x02);
        return b;
    }

    private static List<Op> OneDriveOps(AppSettings s)
    {
        var ops = new List<Op>();
        if (s.Cleanup.DisableOneDrivePrompts is not bool d) return ops;
        if (OneDriveInstalledForUser())
        {
            // Task Manager's own mechanism: the Run entry stays, only the "approved" flag changes.
            // Turning off only reverts our own change: if the user disabled OneDrive in Task Manager
            // themselves, it must stay disabled.
            if (!d)
                ops.Add(Op.Revert(StartupApprovedRun, "OneDrive"));
            else if (!(RegIo.TryRead(StartupApprovedRun, "OneDrive", out _, out var cur)
                       && cur is byte[] b && b.Length > 0 && (b[0] & 1) != 0))
                // Only write when it isn't disabled already (Task Manager stores its own timestamp; keep it).
                ops.Add(new Op(OpType.Set, StartupApprovedRun, "OneDrive", RegistryValueKind.Binary, StartupApprovedData(true)));
        }
        ops.Add(d ? Op.Dword(OneDriveToast, "Enabled", 0) : Op.Revert(OneDriveToast, "Enabled"));
        ops.Add(d ? Op.Dword(AccountNotifKey, "EnableAccountNotifications", 0) : Op.Revert(AccountNotifKey, "EnableAccountNotifications"));
        return ops;
    }

    private static bool OneDriveDisabledNow()
    {
        if (OneDriveInstalledForUser())
        {
            if (!(RegIo.TryRead(StartupApprovedRun, "OneDrive", out _, out var data)
                  && data is byte[] b && b.Length > 0 && (b[0] & 1) != 0))
                return false;
        }
        return RegIo.GetDword(OneDriveToast, "Enabled") == 0
            && RegIo.GetDword(AccountNotifKey, "EnableAccountNotifications") == 0
            && RegIo.GetDword(EngagementKey, "ScoobeSystemSettingEnabled") == 0;
    }

    /// <summary>ScoobeSystemSettingEnabled is shared by two settings: 0 if either wants it off.</summary>
    private static List<Op> ScoobeOps(AppSettings s)
    {
        var a = s.Cleanup.DisableWelcomeExperience; var b = s.Cleanup.DisableOneDrivePrompts;
        if (a == null && b == null) return new List<Op>();
        bool off = a == true || b == true;
        return One(off ? Op.Dword(EngagementKey, "ScoobeSystemSettingEnabled", 0) : Op.Revert(EngagementKey, "ScoobeSystemSettingEnabled"));
    }

    private static readonly List<Tweak> Tweaks = BuildTweaks();

    private static List<Tweak> BuildTweaks() => new()
    {
        new Tweak
        {
            Id = "taskbar.alignment", Category = TweakCategory.Taskbar, Name = "Taskbar alignment",
            Ops = s => One(Op.Dword(Adv, "TaskbarAl", s.Taskbar.Alignment == TaskbarAlignment.Center ? 1 : 0)),
            Capture = s => s.Taskbar.Alignment = (RegIo.GetDword(Adv, "TaskbarAl") ?? 1) == 0
                ? TaskbarAlignment.Left : TaskbarAlignment.Center,
        },
        new Tweak
        {
            Id = "taskbar.taskview", Category = TweakCategory.Taskbar, Name = "Task View button",
            Ops = s => One(Op.Dword(Adv, "ShowTaskViewButton", B(s.Taskbar.ShowTaskView))),
            Capture = s => s.Taskbar.ShowTaskView = (RegIo.GetDword(Adv, "ShowTaskViewButton") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "taskbar.widgets", Category = TweakCategory.Taskbar, Name = "Widgets button",
            Ops = s => One(Op.Dword(Adv, "TaskbarDa", B(s.Taskbar.ShowWidgets))),
            Capture = s => s.Taskbar.ShowWidgets = (RegIo.GetDword(Adv, "TaskbarDa") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "taskbar.copilot", Category = TweakCategory.Taskbar, Name = "Copilot button",
            Ops = s => One(Op.Dword(Adv, "ShowCopilotButton", B(s.Taskbar.ShowCopilot))),
            Capture = s => s.Taskbar.ShowCopilot = (RegIo.GetDword(Adv, "ShowCopilotButton") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "taskbar.search", Category = TweakCategory.Taskbar, Name = "Taskbar search",
            Ops = s => One(Op.Dword(SearchKey, "SearchboxTaskbarMode", (int)s.Taskbar.Search)),
            Capture = s =>
            {
                int v = RegIo.GetDword(SearchKey, "SearchboxTaskbarMode") ?? 2;
                s.Taskbar.Search = v is >= 0 and <= 3 ? (SearchButtonMode)v : SearchButtonMode.Icon;
            },
        },
        new Tweak
        {
            Id = "taskbar.combine", Category = TweakCategory.Taskbar, Name = "Combine taskbar buttons", NeedsRestart = true,
            Ops = s => new List<Op>
            {
                Op.Dword(Adv, "TaskbarGlomLevel", (int)s.Taskbar.Combine),
                Op.Dword(Adv, "MMTaskbarGlomLevel", (int)s.Taskbar.CombineOtherMonitors),
            },
            Capture = s =>
            {
                static CombineMode Mode(int? v) => v is >= 0 and <= 2 ? (CombineMode)v.Value : CombineMode.Always;
                var main = RegIo.GetDword(Adv, "TaskbarGlomLevel");
                s.Taskbar.Combine = Mode(main);
                s.Taskbar.CombineOtherMonitors = Mode(RegIo.GetDword(Adv, "MMTaskbarGlomLevel") ?? main);
            },
        },
        new Tweak
        {
            Id = "taskbar.autohide", Category = TweakCategory.Taskbar, Also = new[] { (StuckRects, "Settings") }, Name = "Auto-hide taskbar",
            Ops = AutoHideOps,
            Capture = s =>
            {
                var bytes = ReadStuckRects();
                if (bytes != null) s.Taskbar.AutoHide = (bytes[8] & 0x01) != 0;
            },
            Live = s => SetAutoHideLive(s.Taskbar.AutoHide),
        },
        new Tweak
        {
            // Applies live (Explorer re-reads it on the WM_SETTINGCHANGE broadcast), on and off: no restart.
            Id = "taskbar.seconds", Category = TweakCategory.Taskbar, Name = "Seconds in clock",
            Ops = s => One(Op.Dword(Adv, "ShowSecondsInSystemClock", B(s.Taskbar.ShowSecondsInClock))),
            Capture = s => s.Taskbar.ShowSecondsInClock = (RegIo.GetDword(Adv, "ShowSecondsInSystemClock") ?? 0) != 0,
        },
        new Tweak
        {
            Id = "taskbar.endtask", Category = TweakCategory.Taskbar, Name = "End task in taskbar menu",
            Ops = s => One(Op.Dword(Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", B(s.Taskbar.EndTaskInMenu))),
            Capture = s => s.Taskbar.EndTaskInMenu =
                (RegIo.GetDword(Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask") ?? 0) != 0,
        },
        new Tweak
        {
            Id = "taskbar.alldisplays", Category = TweakCategory.Taskbar, Name = "Taskbar on all displays", NeedsRestart = true,
            Ops = s => One(Op.Dword(Adv, "MMTaskbarEnabled", B(s.Taskbar.ShowOnAllDisplays))),
            Capture = s => s.Taskbar.ShowOnAllDisplays = (RegIo.GetDword(Adv, "MMTaskbarEnabled") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "explorer.classicmenu", Category = TweakCategory.Explorer, Name = "Classic context menu", NeedsRestart = true,
            Ops = s => s.Explorer.ClassicContextMenu
                ? One(new Op(OpType.Set, ClassicMenuRoot + @"\InprocServer32", "", RegistryValueKind.String, "", ClassicMenuRoot))
                : One(new Op(OpType.DeleteTree, ClassicMenuRoot, BackupRoot: ClassicMenuRoot)),
            Capture = s => s.Explorer.ClassicContextMenu = RegIo.KeyExists(ClassicMenuRoot + @"\InprocServer32"),
        },
        new Tweak
        {
            Id = "explorer.extensions", Category = TweakCategory.Explorer, Name = "File name extensions",
            Ops = s => One(Op.Dword(Adv, "HideFileExt", s.Explorer.ShowFileExtensions ? 0 : 1)),
            Capture = s => s.Explorer.ShowFileExtensions = (RegIo.GetDword(Adv, "HideFileExt") ?? 1) == 0,
        },
        new Tweak
        {
            Id = "explorer.hidden", Category = TweakCategory.Explorer, Name = "Hidden files",
            Ops = s => One(Op.Dword(Adv, "Hidden", s.Explorer.ShowHiddenFiles ? 1 : 2)),
            Capture = s => s.Explorer.ShowHiddenFiles = (RegIo.GetDword(Adv, "Hidden") ?? 2) == 1,
        },
        new Tweak
        {
            Id = "explorer.launchto", Category = TweakCategory.Explorer, Also = new[] { (Adv, "LaunchTo") }, Name = "Open Explorer to",
            // Capture maps every value except 1 to "false"; don't overwrite other choices (e.g. Downloads = 3).
            Ops = s => s.Explorer.LaunchToThisPC ? One(Op.Dword(Adv, "LaunchTo", 1))
                : RegIo.GetDword(Adv, "LaunchTo") is int cur && cur != 1 ? new List<Op>() : One(Op.Dword(Adv, "LaunchTo", 2)),
            Capture = s => s.Explorer.LaunchToThisPC = (RegIo.GetDword(Adv, "LaunchTo") ?? 2) == 1,
        },
        new Tweak
        {
            Id = "explorer.compact", Category = TweakCategory.Explorer, Name = "Compact mode",
            Ops = s => One(Op.Dword(Adv, "UseCompactMode", B(s.Explorer.CompactMode))),
            Capture = s => s.Explorer.CompactMode = (RegIo.GetDword(Adv, "UseCompactMode") ?? 0) != 0,
        },
        new Tweak
        {
            Id = "explorer.fullpath", Category = TweakCategory.Explorer, Name = "Full path in title bar",
            Ops = s => One(Op.Dword(CabinetState, "FullPath", B(s.Explorer.FullPathInTitleBar))),
            Capture = s => s.Explorer.FullPathInTitleBar = (RegIo.GetDword(CabinetState, "FullPath") ?? 0) != 0,
        },
        new Tweak
        {
            Id = "explorer.hidehome", Category = TweakCategory.Explorer, Name = "Hide Home in navigation pane", NeedsRestart = true,
            Ops = s => One(Pinned(HomeClsid, s.Explorer.HideHomeInNavPane)),
            Capture = s => s.Explorer.HideHomeInNavPane = RegIo.GetDword(HomeClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.hidegallery", Category = TweakCategory.Explorer, Name = "Hide Gallery in navigation pane", NeedsRestart = true,
            Ops = s => One(Pinned(GalleryClsid, s.Explorer.HideGalleryInNavPane)),
            Capture = s => s.Explorer.HideGalleryInNavPane = RegIo.GetDword(GalleryClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.websearch", Category = TweakCategory.Explorer,
            Also = new[] { (SearchKey, "BingSearchEnabled"), (SearchKey, "CortanaConsent") }, Name = "Web search in Start", NeedsRestart = true,
            // HKCU\Software\Policies is read-only for standard users, so use the per-user Search values.
            // When off, only remove values that are 0 (what we write); never delete a user's own non-zero value.
            Ops = s => s.Explorer.DisableWebSearchInStart
                ? new List<Op> { Op.Dword(SearchKey, "BingSearchEnabled", 0), Op.Dword(SearchKey, "CortanaConsent", 0) }
                : new[] { "BingSearchEnabled", "CortanaConsent" }
                    .Where(n => RegIo.GetDword(SearchKey, n) == 0).Select(n => Op.Delete(SearchKey, n)).ToList(),
            Capture = s => s.Explorer.DisableWebSearchInStart =
                RegIo.GetDword(SearchKey, "BingSearchEnabled") == 0,
        },
        new Tweak
        {
            Id = "theme.apps", Category = TweakCategory.Explorer, Name = "App color mode",
            Ops = s => OptBool(Personalize, "AppsUseLightTheme", s.General.DarkAppMode, invert: true),
            Capture = s => s.General.DarkAppMode = (RegIo.GetDword(Personalize, "AppsUseLightTheme") ?? 1) == 0,
        },
        new Tweak
        {
            Id = "theme.system", Category = TweakCategory.Explorer, Name = "Windows color mode",
            Ops = s => OptBool(Personalize, "SystemUsesLightTheme", s.General.DarkSystemMode, invert: true),
            Capture = s => s.General.DarkSystemMode = (RegIo.GetDword(Personalize, "SystemUsesLightTheme") ?? 1) == 0,
        },
        new Tweak
        {
            Id = "taskbar.showdesktop", Category = TweakCategory.Taskbar, Name = "Show desktop corner",
            Ops = s => OptBool(Adv, "TaskbarSd", s.Taskbar.ShowDesktopCorner),
            Capture = s => s.Taskbar.ShowDesktopCorner = (RegIo.GetDword(Adv, "TaskbarSd") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "taskbar.badges", Category = TweakCategory.Taskbar, Name = "Taskbar badges",
            Ops = s => OptBool(Adv, "TaskbarBadges", s.Taskbar.ShowBadges),
            Capture = s => s.Taskbar.ShowBadges = (RegIo.GetDword(Adv, "TaskbarBadges") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "explorer.recent", Category = TweakCategory.Explorer, Name = "Recent files in Explorer",
            Ops = s => OptBool(ExplorerKey, "ShowRecent", s.Explorer.ShowRecentFiles),
            Capture = s => s.Explorer.ShowRecentFiles = (RegIo.GetDword(ExplorerKey, "ShowRecent") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "explorer.frequent", Category = TweakCategory.Explorer, Name = "Frequent folders in Explorer",
            Ops = s => OptBool(ExplorerKey, "ShowFrequent", s.Explorer.ShowFrequentFolders),
            Capture = s => s.Explorer.ShowFrequentFolders = (RegIo.GetDword(ExplorerKey, "ShowFrequent") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "start.trackdocs", Category = TweakCategory.Explorer, Name = "Recent files in Windows Start",
            Ops = s => OptBool(Adv, "Start_TrackDocs", s.Explorer.StartTrackDocs),
            Capture = s => s.Explorer.StartTrackDocs = (RegIo.GetDword(Adv, "Start_TrackDocs") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "start.trackapps", Category = TweakCategory.Explorer, Name = "Recent apps in Windows Start",
            Ops = s => OptBool(Adv, "Start_TrackProgs", s.Explorer.StartTrackApps),
            Capture = s => s.Explorer.StartTrackApps = (RegIo.GetDword(Adv, "Start_TrackProgs") ?? 1) != 0,
        },
        new Tweak
        {
            Id = "explorer.classicalttab", Category = TweakCategory.Explorer, Name = "Classic Alt+Tab", NeedsRestart = true,
            // 1 = classic grid; absent = modern. Off deletes the value.
            Ops = s => s.Explorer.ClassicAltTab is bool b
                ? One(b ? Op.Dword(ExplorerKey, "AltTabSettings", 1) : Op.Delete(ExplorerKey, "AltTabSettings"))
                : new List<Op>(),
            Capture = s => s.Explorer.ClassicAltTab = RegIo.GetDword(ExplorerKey, "AltTabSettings") == 1,
        },
        Cleanup("cleanup.startsuggestions", "Start suggestions", s => s.Cleanup.DisableStartSuggestions,
            (s, v) => s.Cleanup.DisableStartSuggestions = v, false,
            (CdmKey, "SystemPaneSuggestionsEnabled"), (CdmKey, "SubscribedContent-338388Enabled"), (Adv, "Start_IrisRecommendations")),
        Cleanup("cleanup.tips", "Windows tips", s => s.Cleanup.DisableTips, (s, v) => s.Cleanup.DisableTips = v, false,
            (CdmKey, "SubscribedContent-338389Enabled"), (CdmKey, "SoftLandingEnabled")),
        Cleanup("cleanup.lockscreen", "Lock screen tips", s => s.Cleanup.DisableLockScreenTips,
            (s, v) => s.Cleanup.DisableLockScreenTips = v, false,
            (CdmKey, "RotatingLockScreenOverlayEnabled"), (CdmKey, "SubscribedContent-338387Enabled")),
        Cleanup("cleanup.settingssuggestions", "Settings suggestions", s => s.Cleanup.DisableSettingsSuggestions,
            (s, v) => s.Cleanup.DisableSettingsSuggestions = v, false,
            (CdmKey, "SubscribedContent-338393Enabled"), (CdmKey, "SubscribedContent-353694Enabled"), (CdmKey, "SubscribedContent-353696Enabled")),
        new Tweak
        {
            Id = "cleanup.welcome", Category = TweakCategory.Extras, Name = "Welcome experience",
            Ops = s => Group(s.Cleanup.DisableWelcomeExperience, (CdmKey, "SubscribedContent-310093Enabled")),
            Capture = s => s.Cleanup.DisableWelcomeExperience =
                AllZero((CdmKey, "SubscribedContent-310093Enabled"), (EngagementKey, "ScoobeSystemSettingEnabled")),
        },
        new Tweak { Id = "cleanup.scoobe", Category = TweakCategory.Extras, Name = "Finish setting up your device", Ops = ScoobeOps },
        Cleanup("cleanup.explorerads", "Explorer ads", s => s.Cleanup.DisableExplorerAds,
            (s, v) => s.Cleanup.DisableExplorerAds = v, false, (Adv, "ShowSyncProviderNotifications")),
        Cleanup("cleanup.startaccount", "Start account notifications", s => s.Cleanup.DisableStartAccountNotifications,
            (s, v) => s.Cleanup.DisableStartAccountNotifications = v, false, (Adv, "Start_AccountNotifications")),
        new Tweak
        {
            Id = "cleanup.onedrive", Category = TweakCategory.Extras, Name = "OneDrive prompts", Ops = OneDriveOps,
            // OneDriveOps only touches StartupApproved\Run while OneDrive's Run entry exists: declare it so a
            // reset still finds (and restores) our change after OneDrive removed or hasn't re-added that entry.
            Also = new[] { (StartupApprovedRun, "OneDrive") },
            Capture = s => s.Cleanup.DisableOneDrivePrompts = OneDriveDisabledNow(),
        },
        new Tweak
        {
            Id = "start.layout", Category = TweakCategory.Explorer, Name = "Windows Start layout",
            Ops = s => s.Explorer.StartLayout is int l ? One(Op.Dword(Adv, "Start_Layout", Math.Clamp(l, 0, 2))) : new List<Op>(),
            Capture = s => s.Explorer.StartLayout = Math.Clamp(RegIo.GetDword(Adv, "Start_Layout") ?? 0, 0, 2),
        },
    };

    // ---- auto-hide ----

    private static byte[]? ReadStuckRects()
    {
        try
        {
            if (RegIo.TryRead(StuckRects, "Settings", out var kind, out var data)
                && kind == RegistryValueKind.Binary && data is byte[] b && b.Length > 8)
                return b;
        }
        catch (Exception ex) { Log.Warn("Could not read StuckRects3: " + ex.Message); }
        return null;
    }

    private static List<Op> AutoHideOps(AppSettings s)
    {
        var current = ReadStuckRects();
        if (current == null) return new List<Op>(); // layout unknown: leave to the live API only
        var copy = (byte[])current.Clone();
        copy[8] = (byte)((copy[8] & ~0x01) | (s.Taskbar.AutoHide ? 0x01 : 0x00) | 0x02);
        return One(new Op(OpType.Set, StuckRects, "Settings", RegistryValueKind.Binary, copy));
    }

    private static void SetAutoHideLive(bool autoHide)
    {
        var hwnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (hwnd == IntPtr.Zero) return;
        var abd = new NativeMethods.APPBARDATA { cbSize = (uint)Marshal.SizeOf<NativeMethods.APPBARDATA>(), hWnd = hwnd };
        long state = (long)NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETSTATE, ref abd);
        bool current = (state & NativeMethods.ABS_AUTOHIDE) != 0;
        if (current == autoHide) return;
        abd = new NativeMethods.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = hwnd,
            lParam = (IntPtr)(autoHide ? NativeMethods.ABS_AUTOHIDE : NativeMethods.ABS_ALWAYSONTOP),
        };
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETSTATE, ref abd);
    }

    // ---- public API ----

    /// <summary>True when the global switch and the category's own switch are both on.</summary>
    public static bool CategoryEnabled(AppSettings s, TweakCategory c) => s.General.ManageTweaks && c switch
    {
        TweakCategory.Taskbar => s.General.ManageTaskbar,
        TweakCategory.Explorer => s.General.ManageExplorer,
        TweakCategory.Extras => s.General.ManageExtras,
        _ => false,
    };

    /// <summary>Reads the current Windows state into the settings (used on first run).</summary>
    public static void CaptureCurrentState(AppSettings settings)
    {
        foreach (var t in Tweaks)
        {
            try { t.Capture?.Invoke(settings); }
            catch (Exception ex) { Log.Error($"Capture of '{t.Id}' failed", ex); }
        }
    }

    /// <summary>
    /// Fills settings that are still null (added in a newer version) with the current Windows state,
    /// so old settings files neither overwrite Windows with guesses nor show blank toggles.
    /// </summary>
    public static void CaptureMissing(AppSettings settings)
    {
        try
        {
            var probe = new AppSettings();
            CaptureCurrentState(probe);
            Fill(settings.General, probe.General);
            Fill(settings.Taskbar, probe.Taskbar);
            Fill(settings.Explorer, probe.Explorer);
            Fill(settings.Cleanup, probe.Cleanup);
        }
        catch (Exception ex) { Log.Error("CaptureMissing failed", ex); }

        static void Fill(object dst, object src)
        {
            foreach (var p in dst.GetType().GetProperties())
            {
                if (!p.CanRead || !p.CanWrite || Nullable.GetUnderlyingType(p.PropertyType) == null) continue;
                if (p.GetValue(dst) == null) p.SetValue(dst, p.GetValue(src));
            }
        }
    }

    /// <summary>Writes every tweak whose registry state differs from the settings. Never throws.</summary>
    public static ApplyResult ApplyAll(AppSettings settings, bool restartExplorerIfNeeded)
    {
        var result = new ApplyResult();
        bool adopted = false;
        lock (Gate)
        {
            if (!settings.General.ManageTweaks) return result;
            // Alignment changed in Windows Settings (while EzShell was running or not): keep the user's choice.
            if (CategoryEnabled(settings, TweakCategory.Taskbar) && TakeExternalAlignmentLocked() is { } ext)
            {
                settings.Taskbar.Alignment = ext;
                adopted = true;
            }
            foreach (var t in Tweaks)
            {
                if (!CategoryEnabled(settings, t.Category)) continue; // off = leave that category alone
                string? sig = null;
                try
                {
                    var ops = t.Ops(settings);
                    sig = Signature(ops);
                    if (s_refused.TryGetValue(t.Id, out var refusedSig))
                    {
                        // Windows already refused exactly this: don't retry (and log) on every apply.
                        if (refusedSig == sig) continue;
                        s_refused.Remove(t.Id); // the user asked for something else: try again
                    }
                    bool changed = false;
                    foreach (var op in ops)
                        changed |= ApplyOp(op);
                    if (t.Id == "taskbar.alignment")
                        WriteAlignMarker(RegIo.GetDword(Adv, "TaskbarAl") ?? 1); // what EzShell wrote / agreed with
                    if (changed)
                    {
                        result.Changed.Add(t.Id);
                        if (t.NeedsRestart) result.NeedsRestart = true;
                        Log.Info($"Tweak applied: {t.Id}");
                    }
                    t.Live?.Invoke(settings);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
                {
                    Log.Warn($"Tweak '{t.Id}' blocked: {ex.Message}");
                    if (sig != null) s_refused[t.Id] = sig;
                    result.Refused.Add(t.Id);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name,
                        $"{t.Name}: couldn't change — Windows blocks this value, so it stays as Windows has it"));
                }
                catch (Exception ex)
                {
                    Log.Error($"Tweak '{t.Id}' failed", ex);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name, $"{t.Name}: couldn't change ({ex.Message})"));
                }
            }

        }

        if (adopted) RaiseAdopted();

        // Outside the lock and off this thread: the broadcast can block for seconds on hung windows.
        if (result.Changed.Count > 0) NativeMethods.BroadcastSettingChangeAsync();

        if (result.NeedsRestart && restartExplorerIfNeeded) ExplorerRestart.Restart();
        return result;
    }

    // ---- Values Windows refuses ----------------------------------------------------------------------
    // Some values can't be written even in HKCU (e.g. TaskbarDa, the Widgets button, on 24H2+: access denied).
    // EzShell remembers, per tweak, the exact ops Windows refused and doesn't retry them on every later apply
    // (which would log a warning after every unrelated change). The settings owner then calls AdoptRefused so
    // the switch shows the value Windows actually kept. Choosing a different value for that setting clears the
    // memory and is tried again. In memory only: after a restart EzShell tries once more.
    private static readonly Dictionary<string, string> s_refused = new();

    private static string Signature(List<Op> ops) => string.Join("|", ops.Select(o =>
        $"{o.Type}:{o.Key}\\{o.Name}:{o.Kind}=" + o.Data switch
        {
            null => "",
            byte[] b => Convert.ToBase64String(b),
            string[] a => string.Join("\0", a),
            var d => Convert.ToString(d, System.Globalization.CultureInfo.InvariantCulture),
        }));

    /// <summary>
    /// For each tweak Windows refused to write, reads the value Windows kept back into <paramref name="live"/>
    /// (unless that setting was changed again meanwhile). Returns true if a setting changed (the caller saves).
    /// Call on the thread that owns the live settings, after <see cref="ApplyAll"/>. Never throws.
    /// </summary>
    public static bool AdoptRefused(AppSettings live)
    {
        bool any = false;
        lock (Gate)
        {
            foreach (var (id, sig) in s_refused.ToList())
            {
                var t = Tweaks.FirstOrDefault(x => x.Id == id);
                if (t?.Capture == null) continue; // nothing to read back; the memory still stops the retries
                try
                {
                    if (Signature(t.Ops(live)) != sig) continue; // changed again since: the next apply tries it
                    var before = JsonSerializer.Serialize(live, AppSettings.JsonOptions);
                    t.Capture(live);
                    if (JsonSerializer.Serialize(live, AppSettings.JsonOptions) == before) continue;
                    // The setting now matches Windows. If the user picks the refused value again, try again.
                    s_refused.Remove(id);
                    any = true;
                    Log.Info($"Tweak '{id}': Windows kept its own value; EzShell's setting now shows it");
                }
                catch (Exception ex) { Log.Warn($"Reading back '{id}' failed: {ex.Message}"); }
            }
        }
        return any;
    }

    /// <summary>Puts back every value EzShell changed, then restarts Explorer once. Never throws.</summary>
    public static void RestoreAll()
    {
        try
        {
            int count;
            lock (Gate)
            {
                count = RegistryBackup.RestoreAll();
                s_refused.Clear(); // back to Windows' values: nothing EzShell asked for is pending any more
            }
            Log.Info($"Restored {count} registry entries");
            if (count > 0)
            {
                NativeMethods.BroadcastSettingChange();
                ExplorerRestart.Restart();
            }
        }
        catch (Exception ex) { Log.Error("RestoreAll failed", ex); }
    }

    /// <summary>
    /// Reverts only the values EzShell backed up for the tweaks of one category ("Reset this page"), then restarts
    /// Explorer only if a reverted tweak needs it (and <paramref name="restartExplorerIfNeeded"/>). Returns the
    /// number of restored registry entries. Never throws; blocks (registry + possibly Explorer restart), so call off the UI thread.
    /// </summary>
    public static int RestoreCategory(TweakCategory category, bool restartExplorerIfNeeded = true)
    {
        try
        {
            bool needsRestart = false, autoHide = false;
            int count = 0;
            lock (Gate)
            {
                foreach (var t in Tweaks.Where(t => t.Category == category))
                {
                    s_refused.Remove(t.Id);
                    var (values, trees) = KeysOf(t);
                    int n = RegistryBackup.RevertMatching(e => e.Type == "tree"
                        ? trees.Contains(e.Key)
                        : values.Contains(e.Key + "\\" + e.Name));
                    if (n == 0) continue;
                    count += n;
                    needsRestart |= t.NeedsRestart;
                    autoHide |= t.Id == "taskbar.autohide";
                }
                if (autoHide)
                {
                    var b = ReadStuckRects();
                    if (b != null) SetAutoHideLive((b[8] & 0x01) != 0);
                }
            }
            Log.Info($"Restored {count} registry entries of category {category}");
            if (count > 0)
            {
                NativeMethods.BroadcastSettingChange();
                if (needsRestart && restartExplorerIfNeeded) ExplorerRestart.Restart();
            }
            return count;
        }
        catch (Exception ex) { Log.Error($"RestoreCategory({category}) failed", ex); return 0; }
    }

    /// <summary>
    /// Every (key\name) value and tree root a tweak can touch: probes Ops with all switches on and all off,
    /// plus the explicitly declared <see cref="Tweak.Also"/> values.
    /// </summary>
    private static (HashSet<string> Values, HashSet<string> Trees) KeysOf(Tweak t)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var on in new[] { true, false })
        {
            try
            {
                var probe = new AppSettings();
                SetAllToggles(probe.General, on); SetAllToggles(probe.Taskbar, on);
                SetAllToggles(probe.Explorer, on); SetAllToggles(probe.Cleanup, on);
                foreach (var op in t.Ops(probe))
                {
                    if (op.BackupRoot != null || op.Type == OpType.DeleteTree) trees.Add(op.BackupRoot ?? op.Key);
                    else values.Add(op.Key + "\\" + op.Name);
                }
            }
            catch (Exception ex) { Log.Warn($"Probing '{t.Id}' failed: {ex.Message}"); }
        }
        if (t.Also != null) foreach (var (k, n) in t.Also) values.Add(k + "\\" + n);
        return (values, trees);
    }

    private static void SetAllToggles(object target, bool on)
    {
        foreach (var p in target.GetType().GetProperties())
        {
            if (!p.CanWrite) continue;
            if (p.PropertyType == typeof(bool) || p.PropertyType == typeof(bool?)) p.SetValue(target, on);
            else if (p.PropertyType == typeof(int?)) p.SetValue(target, on ? 0 : 1);
        }
    }

    /// <summary>Applies one op; returns true if something was changed.</summary>
    private static bool ApplyOp(Op op)
    {
        switch (op.Type)
        {
            case OpType.Set:
            {
                if (RegIo.TryRead(op.Key, op.Name, out var kind, out var data)
                    && RegIo.ValuesEqual(kind, data, op.Kind, op.Data))
                    return false;
                var entry = op.BackupRoot != null ? RegistryBackup.EnsureTree(op.BackupRoot) : RegistryBackup.EnsureValue(op.Key, op.Name);
                try { RegIo.Write(op.Key, op.Name, op.Kind, op.Data!); }
                catch { if (entry != null) RegistryBackup.Remove(entry); throw; }
                return true;
            }
            case OpType.DeleteValue:
            {
                if (!RegIo.TryRead(op.Key, op.Name, out _, out _)) return false;
                var entry = RegistryBackup.EnsureValue(op.Key, op.Name);
                try { RegIo.DeleteValue(op.Key, op.Name); }
                catch { if (entry != null) RegistryBackup.Remove(entry); throw; }
                return true;
            }
            case OpType.Revert:
                return RegistryBackup.RevertValue(op.Key, op.Name);
            case OpType.DeleteTree:
            {
                if (!RegIo.KeyExists(op.Key)) return false;
                var entry = RegistryBackup.EnsureTree(op.BackupRoot ?? op.Key);
                try { RegIo.DeleteTree(op.Key); }
                catch { if (entry != null) RegistryBackup.Remove(entry); throw; }
                return true;
            }
        }
        return false;
    }
}
