using System.Security;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.Tweaks;

public sealed record TweakFailure(string Id, string Name, string Message);

public sealed class ApplyResult
{
    public bool NeedsRestart { get; set; }
    public List<string> Changed { get; } = new();
    public List<TweakFailure> Failures { get; } = new();
}

internal sealed class Tweak
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Registry values this tweak may touch that Ops can't reveal without reading the registry (for RestoreTweaks).</summary>
    public (string Key, string Name)[]? Also { get; init; }
    public bool NeedsRestart { get; init; }
    /// <summary>The switch in the settings.</summary>
    public required Func<ExplorerSettings, bool?> Get { get; init; }
    public required Action<ExplorerSettings, bool> Set { get; init; }
    /// <summary>The registry changes that turn it on or off.</summary>
    public required Func<bool, List<Op>> Ops { get; init; }
    /// <summary>Whether Windows has it on now.</summary>
    public required Func<bool> Capture { get; init; }
}

/// <summary>
/// The few Windows values EzShell can change: File Explorer options Windows has no switch for. Windows is the
/// source of truth: nothing here runs at startup. The settings window reads the live state when it opens
/// (<see cref="CaptureCurrentState"/>) and writes only what the user switches there (<see cref="ApplyAll"/>):
/// a switch that still has the value last read from or written to Windows is left alone.
/// Every value is backed up before EzShell first changes it, so it can be put back (<see cref="RestoreAll"/>).
/// </summary>
public static class TweakEngine
{
    private const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string ClassicMenuRoot = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    /// <summary>Windows ignores the first override alone since the November 2026 update (KB5132061). Undocumented.</summary>
    private const string ClassicMenuRoot2 = @"Software\Classes\CLSID\{51668040-5e31-4023-bbe3-149163bd80f1}";
    private const string ClassicMenuId = "explorer.classicmenu";
    private const string LastActiveClickId = "taskbar.lastactiveclick";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string AdvancedKey = ExplorerKey + @"\Advanced";
    private const string PinnedValue = "System.IsPinnedToNameSpaceTree";

    private static readonly object Gate = new();

    /// <summary>
    /// What each switch was when it was last read from or written to Windows. Anything can save the settings (a pin,
    /// the theme), and on/off doesn't describe every registry state, so writing on every save would change values
    /// the user never touched. Only a switch that differs from this is written.
    /// </summary>
    private static readonly Dictionary<string, bool?> Known = new();

    /// <summary>Hide = pin flag 0; show = remove the value (Windows' default).</summary>
    private static List<Op> Pinned(string clsid, bool hide) =>
        new() { hide ? Op.Dword(clsid, PinnedValue, 0) : Op.Delete(clsid, PinnedValue) };

    /// <summary>An empty InprocServer32 for this user hides the machine-wide class, so Explorer can't load the new menu.</summary>
    private static Op HideClass(string root) => new(OpType.Set, root + @"\InprocServer32", "", RegistryValueKind.String, "", root);

    private static readonly List<Tweak> Tweaks = BuildTweaks();

    private static List<Tweak> BuildTweaks() => new()
    {
        new Tweak
        {
            Id = ClassicMenuId, Name = L.T("Classic context menu"), NeedsRestart = true,
            Get = e => e.ClassicContextMenu, Set = (e, on) => e.ClassicContextMenu = on,
            Ops = on => on
                ? new() { HideClass(ClassicMenuRoot), HideClass(ClassicMenuRoot2) }
                : new() { new Op(OpType.DeleteTree, ClassicMenuRoot, BackupRoot: ClassicMenuRoot),
                          new Op(OpType.DeleteTree, ClassicMenuRoot2, BackupRoot: ClassicMenuRoot2) },
            // The first key alone counts as on: that is what earlier EzShell versions and most guides write.
            Capture = () => RegIo.KeyExists(ClassicMenuRoot + @"\InprocServer32"),
        },
        new Tweak
        {
            Id = "explorer.hidehome", Name = L.T("Hide Home in navigation pane"), NeedsRestart = true,
            Get = e => e.HideHomeInNavPane, Set = (e, on) => e.HideHomeInNavPane = on,
            Ops = on => Pinned(HomeClsid, on),
            Capture = () => RegIo.GetDword(HomeClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.hidegallery", Name = L.T("Hide Gallery in navigation pane"), NeedsRestart = true,
            Get = e => e.HideGalleryInNavPane, Set = (e, on) => e.HideGalleryInNavPane = on,
            Ops = on => Pinned(GalleryClsid, on),
            Capture = () => RegIo.GetDword(GalleryClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.websearch", Name = L.T("Web search in Start"), NeedsRestart = true,
            Get = e => e.DisableWebSearchInStart, Set = (e, on) => e.DisableWebSearchInStart = on,
            Also = new[] { (SearchKey, "BingSearchEnabled"), (SearchKey, "CortanaConsent") },
            // HKCU\Software\Policies is read-only for standard users, so use the per-user Search values.
            // When off, only remove values that are 0 (what we write); never delete a user's own non-zero value.
            Ops = on => on
                ? new() { Op.Dword(SearchKey, "BingSearchEnabled", 0), Op.Dword(SearchKey, "CortanaConsent", 0) }
                : new[] { "BingSearchEnabled", "CortanaConsent" }
                    .Where(n => RegIo.GetDword(SearchKey, n) == 0).Select(n => Op.Delete(SearchKey, n)).ToList(),
            Capture = () => RegIo.GetDword(SearchKey, "BingSearchEnabled") == 0,
        },
        new Tweak
        {
            Id = "explorer.classicalttab", Name = L.T("Classic Alt+Tab"), NeedsRestart = true,
            Get = e => e.ClassicAltTab, Set = (e, on) => e.ClassicAltTab = on,
            // 1 = classic grid; absent = modern. Off deletes the value.
            Ops = on => new() { on ? Op.Dword(ExplorerKey, "AltTabSettings", 1) : Op.Delete(ExplorerKey, "AltTabSettings") },
            Capture = () => RegIo.GetDword(ExplorerKey, "AltTabSettings") == 1,
        },
        new Tweak
        {
            Id = LastActiveClickId, Name = L.T("Taskbar button opens the last used window"), NeedsRestart = true,
            Get = e => e.LastActiveClick, Set = (e, on) => e.LastActiveClick = on,
            // 1 = go to the last used window; absent = show the window previews. Off deletes the value.
            Ops = on => new() { on ? Op.Dword(AdvancedKey, "LastActiveClick", 1) : Op.Delete(AdvancedKey, "LastActiveClick") },
            Capture = () => RegIo.GetDword(AdvancedKey, "LastActiveClick") == 1,
        },
    };

    // ---- public API ----

    /// <summary>
    /// Reads the live Windows state of every tweak into <paramref name="settings"/>.Explorer (overwrites; none
    /// is null afterwards, except one whose read failed). Writes nothing. Never throws.
    /// </summary>
    public static void CaptureCurrentState(AppSettings settings)
    {
        foreach (var t in Tweaks)
        {
            bool? state;
            try
            {
                bool on = t.Capture();
                t.Set(settings.Explorer, on);
                state = on;
            }
            catch (Exception ex)
            {
                Log.Error($"Capture of '{t.Id}' failed", ex);
                state = t.Get(settings.Explorer); // unread, but still only written when the user flips it
            }
            lock (Known) Known[t.Id] = state;
        }
    }

    /// <summary>
    /// True when classic context menus were turned on without the second key that newer Windows updates need
    /// (by an earlier EzShell version or another tool).
    /// </summary>
    public static bool ClassicMenuIncomplete()
    {
        try
        {
            return RegIo.KeyExists(ClassicMenuRoot + @"\InprocServer32") && !RegIo.KeyExists(ClassicMenuRoot2 + @"\InprocServer32");
        }
        catch (Exception ex) { Log.Warn("Checking the classic context menu keys failed: " + ex.Message); return false; }
    }

    /// <summary>Makes the next <see cref="ApplyAll"/> write the classic context menu switch again, adding what is missing.</summary>
    public static void RepairClassicMenu()
    {
        lock (Known) Known.Remove(ClassicMenuId);
    }

    /// <summary>True when EzShell changed the "last used window" value and it still differs from its original.</summary>
    public static bool ChangedLastActiveClick()
    {
        try { return RegistryBackup.Any(EntriesOf(Tweaks.First(t => t.Id == LastActiveClickId))); }
        catch (Exception ex) { Log.Warn("Reading the tweak backup failed: " + ex.Message); return false; }
    }

    /// <summary>
    /// Writes each tweak whose switch was changed since it was last read or applied (null = leave Windows alone).
    /// A failed one is tried again on the next call. Never throws.
    /// </summary>
    public static ApplyResult ApplyAll(AppSettings settings, bool restartExplorerIfNeeded)
    {
        var result = new ApplyResult();
        lock (Gate)
        {
            foreach (var t in Tweaks)
            {
                bool? known;
                bool hasKnown;
                lock (Known) hasKnown = Known.TryGetValue(t.Id, out known);
                if (t.Get(settings.Explorer) is not bool wanted || (hasKnown && known == wanted)) continue;
                try
                {
                    bool changed = false;
                    foreach (var op in t.Ops(wanted))
                        changed |= ApplyOp(op);
                    lock (Known) Known[t.Id] = wanted;
                    try { RegistryBackup.DropRestored(EntriesOf(t)); }
                    catch (Exception ex) { Log.Warn($"Tidying the backup of '{t.Id}' failed: {ex.Message}"); }
                    if (changed)
                    {
                        result.Changed.Add(t.Id);
                        if (t.NeedsRestart) result.NeedsRestart = true;
                        Log.Info($"Tweak applied: {t.Id}");
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
                {
                    Log.Warn($"Tweak '{t.Id}' blocked: {ex.Message}");
                    result.Failures.Add(new TweakFailure(t.Id, t.Name,
                        L.F("{0}: couldn't change. Windows blocks this value, so it stays as Windows has it.", t.Name)));
                }
                catch (Exception ex)
                {
                    Log.Error($"Tweak '{t.Id}' failed", ex);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name, L.F("{0}: couldn't change ({1})", t.Name, ex.Message)));
                }
            }
        }

        // Outside the lock and off this thread: the broadcast can block for seconds on hung windows.
        if (result.Changed.Count > 0) NativeMethods.BroadcastSettingChangeAsync();

        if (result.NeedsRestart && restartExplorerIfNeeded) ExplorerRestart.Restart();
        return result;
    }

    /// <summary>
    /// Puts back every value EzShell ever changed (every backup entry, including ones written by older versions
    /// for settings that no longer exist), then restarts Explorer once. Never throws; returns false when something
    /// couldn't be put back.
    /// </summary>
    public static bool RestoreAll()
    {
        try
        {
            int count;
            bool complete;
            lock (Gate) (count, complete) = RegistryBackup.RestoreAll();
            Log.Info($"Restored {count} registry entries{(complete ? "" : ", but not all of them")}");
            if (count > 0)
            {
                NativeMethods.BroadcastSettingChange();
                ExplorerRestart.Restart();
            }
            return complete;
        }
        catch (Exception ex) { Log.Error("RestoreAll failed", ex); return false; }
    }

    /// <summary>
    /// Reverts only the values EzShell backed up for the Explorer page's tweaks ("Reset page"), then restarts
    /// Explorer if one was reverted (and <paramref name="restartExplorerIfNeeded"/>). Returns the number of
    /// restored registry entries. Never throws; blocks (registry + possibly Explorer restart), so call off the UI thread.
    /// </summary>
    public static int RestoreTweaks(bool restartExplorerIfNeeded = true)
    {
        try
        {
            bool needsRestart = false;
            int count = 0;
            lock (Gate)
            {
                foreach (var t in Tweaks)
                {
                    if (t.Id == LastActiveClickId) continue; // its switch is on the Taskbar page
                    int n = RegistryBackup.RevertMatching(EntriesOf(t));
                    if (n == 0) continue;
                    count += n;
                    needsRestart |= t.NeedsRestart;
                }
            }
            Log.Info($"Restored {count} registry entries of the Explorer tweaks");
            if (count > 0)
            {
                NativeMethods.BroadcastSettingChange();
                if (needsRestart && restartExplorerIfNeeded) ExplorerRestart.Restart();
            }
            return count;
        }
        catch (Exception ex) { Log.Error("RestoreTweaks failed", ex); return 0; }
    }

    /// <summary>Matches the backup entries that belong to a tweak.</summary>
    private static Func<BackupEntry, bool> EntriesOf(Tweak t)
    {
        var (values, trees) = KeysOf(t);
        return e => e.Type == "tree" ? trees.Contains(e.Key) : values.Contains(e.Key + "\\" + e.Name);
    }

    /// <summary>
    /// Every (key\name) value and tree root a tweak can touch: probes Ops with every switch on and every switch
    /// off, plus the explicitly declared <see cref="Tweak.Also"/> values.
    /// </summary>
    private static (HashSet<string> Values, HashSet<string> Trees) KeysOf(Tweak t)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var on in new[] { true, false })
        {
            try
            {
                foreach (var op in t.Ops(on))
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
