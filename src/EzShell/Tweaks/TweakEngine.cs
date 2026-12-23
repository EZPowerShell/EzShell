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
    public bool NeedsRestart { get; init; }
    /// <summary>The tweak's switch; null = leave Windows alone.</summary>
    public required Func<ExplorerSettings, bool?> Switch { get; init; }
    /// <summary>The registry changes that switch it on (true) or off (false).</summary>
    public required Func<bool, Op[]> Ops { get; init; }
    /// <summary>Reads the current Windows state into the settings (always sets a non-null value).</summary>
    public required Action<AppSettings> Capture { get; init; }
}

/// <summary>
/// The few Windows values EzShell can change: File Explorer options Windows has no switch for. Windows is the
/// source of truth: nothing here runs at startup. The settings window reads the live state when it opens
/// (<see cref="CaptureCurrentState"/>) and writes only what the user switches there (<see cref="Apply"/>).
/// Every value is backed up before EzShell first changes it, so it can be put back (<see cref="RestoreAll"/>).
/// </summary>
public static class TweakEngine
{
    private const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    /// <summary>File Explorer's new right-click menu. Blocking this class brings the full menu back.</summary>
    private const string NewMenuClsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    /// <summary>Reported to be needed as well since Windows update KB5132061 (November 2026). Not confirmed by us.</summary>
    private const string NewMenuClsid2 = @"Software\Classes\CLSID\{51668040-5e31-4023-bbe3-149163bd80f1}";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string AdvancedKey = ExplorerKey + @"\Advanced";
    private const string PinnedValue = "System.IsPinnedToNameSpaceTree";

    public const string ClassicMenuId = "explorer.classicmenu";

    private static readonly object Gate = new();

    /// <summary>1 or 0 switches it on; without the value Windows uses its default.</summary>
    private static Op[] Dword(string key, string name, int onValue, bool on) =>
        new[] { on ? Op.Dword(key, name, onValue) : Op.UnsetDword(key, name, onValue) };

    private static readonly List<Tweak> Tweaks = new()
    {
        new Tweak
        {
            Id = ClassicMenuId, Name = L.T("Classic context menu"), NeedsRestart = true,
            Switch = e => e.ClassicContextMenu,
            Ops = on => new[] { NewMenuClsid, NewMenuClsid2 }
                .Select(c => on ? Op.BlockClass(c) : Op.UnblockClass(c)).ToArray(),
            // Only the first class: someone with just that one has the classic menu on, except on the Windows
            // versions that need both, where switching off and on again adds the second.
            Capture = s => s.Explorer.ClassicContextMenu = RegIo.IsClassBlocked(NewMenuClsid),
        },
        new Tweak
        {
            Id = "explorer.hidehome", Name = L.T("Hide Home in navigation pane"), NeedsRestart = true,
            Switch = e => e.HideHomeInNavPane,
            Ops = on => Dword(HomeClsid, PinnedValue, 0, on),
            Capture = s => s.Explorer.HideHomeInNavPane = RegIo.GetDword(HomeClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.hidegallery", Name = L.T("Hide Gallery in navigation pane"), NeedsRestart = true,
            Switch = e => e.HideGalleryInNavPane,
            Ops = on => Dword(GalleryClsid, PinnedValue, 0, on),
            Capture = s => s.Explorer.HideGalleryInNavPane = RegIo.GetDword(GalleryClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.websearch", Name = L.T("Web search in Start"), NeedsRestart = true,
            Switch = e => e.DisableWebSearchInStart,
            // HKCU\Software\Policies is read-only for standard users, so use the per-user Search values.
            Ops = on => new[] { "BingSearchEnabled", "CortanaConsent" }.SelectMany(n => Dword(SearchKey, n, 0, on)).ToArray(),
            Capture = s => s.Explorer.DisableWebSearchInStart = RegIo.GetDword(SearchKey, "BingSearchEnabled") == 0,
        },
        new Tweak
        {
            Id = "explorer.classicalttab", Name = L.T("Classic Alt+Tab"), NeedsRestart = true,
            Switch = e => e.ClassicAltTab,
            Ops = on => Dword(ExplorerKey, "AltTabSettings", 1, on),
            Capture = s => s.Explorer.ClassicAltTab = RegIo.GetDword(ExplorerKey, "AltTabSettings") == 1,
        },
        new Tweak
        {
            Id = "taskbar.lastactiveclick", Name = L.T("Taskbar button opens the last used window"), NeedsRestart = true,
            Switch = e => e.LastActiveClick,
            Ops = on => Dword(AdvancedKey, "LastActiveClick", 1, on),
            Capture = s => s.Explorer.LastActiveClick = RegIo.GetDword(AdvancedKey, "LastActiveClick") == 1,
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
            try { t.Capture(settings); }
            catch (Exception ex) { Log.Error($"Capture of '{t.Id}' failed", ex); }
        }
    }

    /// <summary>
    /// The classic menu is on, but only through the class that was enough before <see cref="NewMenuClsid2"/>: by an
    /// earlier EzShell or another tool.
    /// </summary>
    public static bool ClassicMenuIncomplete()
    {
        try { return RegIo.IsClassBlocked(NewMenuClsid) && !RegIo.IsClassBlocked(NewMenuClsid2); }
        catch (Exception ex) { Log.Warn("Checking the classic context menu failed: " + ex.Message); return false; }
    }

    /// <summary>
    /// Ids of the tweaks whose switch isn't the same in both; one that is null afterwards doesn't count. Only these
    /// may be written: a switch shows less than the registry holds (values of other tools read as plain "off").
    /// </summary>
    public static List<string> Changed(ExplorerSettings before, ExplorerSettings after) =>
        Tweaks.Where(t => t.Switch(after) != null && t.Switch(after) != t.Switch(before)).Select(t => t.Id).ToList();

    /// <summary>Writes the tweaks named in <paramref name="ids"/> the way the settings have them. Never throws.</summary>
    public static ApplyResult Apply(AppSettings settings, IReadOnlyCollection<string> ids, bool restartExplorerIfNeeded)
    {
        var result = new ApplyResult();
        lock (Gate)
        {
            foreach (var t in Tweaks)
            {
                if (!ids.Contains(t.Id) || t.Switch(settings.Explorer) is not { } on) continue;
                try
                {
                    bool changed = false;
                    foreach (var op in t.Ops(on))
                        changed |= ApplyOp(op);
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
                        L.F("{0}: not changed. Windows blocks this setting.", t.Name)));
                }
                catch (BackupException ex)
                {
                    Log.Error($"Tweak '{t.Id}' not applied", ex);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name, L.F("{0}: not changed. {1}", t.Name, ex.Message)
                        + (ex.Damaged ? " " + L.T("\"Restore all Windows defaults\" on the Advanced page lets it start over.") : "")));
                }
                catch (Exception ex)
                {
                    Log.Error($"Tweak '{t.Id}' failed", ex);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name, L.F("{0}: not changed. {1}", t.Name, ex.Message)));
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
    /// for settings that no longer exist), then restarts Explorer once. Never throws.
    /// </summary>
    public static RestoreResult RestoreAll()
    {
        try
        {
            RestoreResult result;
            lock (Gate) result = RegistryBackup.RestoreAll();
            Log.Info($"Restored {result.Restored} registry entries, {result.Failed} failed. {result.Problem}");
            if (result.Restored > 0)
            {
                NativeMethods.BroadcastSettingChange();
                ExplorerRestart.Restart();
            }
            return result;
        }
        catch (Exception ex) { return RestoreFailed("RestoreAll", ex); }
    }

    /// <summary>
    /// Reverts only the values EzShell backed up for the current tweaks ("Reset this page"), then restarts
    /// Explorer if one was reverted (and <paramref name="restartExplorerIfNeeded"/>).
    /// Never throws; blocks (registry + possibly Explorer restart), so call off the UI thread.
    /// </summary>
    public static RestoreResult RestoreTweaks(bool restartExplorerIfNeeded = true)
    {
        try
        {
            bool needsRestart = false;
            var result = new RestoreResult(0, 0);
            lock (Gate)
            {
                foreach (var t in Tweaks)
                {
                    var (values, trees) = KeysOf(t);
                    var one = RegistryBackup.RevertMatching(e => e.Type == "tree"
                        ? trees.Contains(e.Key)
                        : values.Contains(e.Key + "\\" + e.Name));
                    result = result.Add(one);
                    needsRestart |= one.Restored > 0 && t.NeedsRestart;
                }
            }
            Log.Info($"Restored {result.Restored} registry entries of the Explorer tweaks, {result.Failed} failed");
            if (result.Restored > 0)
            {
                NativeMethods.BroadcastSettingChange();
                if (needsRestart && restartExplorerIfNeeded) ExplorerRestart.Restart();
            }
            return result;
        }
        catch (Exception ex) { return RestoreFailed("RestoreTweaks", ex); }
    }

    private static RestoreResult RestoreFailed(string what, Exception ex)
    {
        Log.Error(what + " failed", ex);
        return new RestoreResult(0, 0, ex is BackupException ? ex.Message : L.T("Something went wrong. Details are in the log."));
    }

    /// <summary>Every (key\name) value and COM class key a tweak can touch.</summary>
    private static (HashSet<string> Values, HashSet<string> Trees) KeysOf(Tweak t)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in t.Ops(true))
        {
            if (op.ClassKey != null) trees.Add(op.ClassKey);
            else values.Add(op.Key + "\\" + op.Name);
        }
        return (values, trees);
    }

    /// <summary>Applies one op; returns true if something was changed.</summary>
    private static bool ApplyOp(Op op)
    {
        BackupEntry? Backup() => op.ClassKey != null ? RegistryBackup.EnsureTree(op.ClassKey) : RegistryBackup.EnsureValue(op.Key, op.Name);
        bool IsOn() => op.ClassKey != null ? RegIo.IsClassBlocked(op.ClassKey)
            : RegIo.TryRead(op.Key, op.Name, out var kind, out var data) && RegIo.ValuesEqual(kind, data, op.Kind, op.Data);

        if (op.Type == OpType.Set)
        {
            if (IsOn()) return false;
            var added = Backup();
            try { RegIo.Write(op.Key, op.Name, op.Kind, op.Data!); }
            catch { if (added != null) RegistryBackup.Remove(added); throw; }
            return true;
        }

        bool reverted = op.ClassKey != null ? RegistryBackup.Revert("tree", op.ClassKey, "") : RegistryBackup.Revert("value", op.Key, op.Name);
        if (!IsOn()) return reverted;
        var entry = Backup();
        try
        {
            if (op.ClassKey != null) { RegIo.DeleteTree(op.Key); RegIo.DeleteKeyIfEmpty(op.ClassKey); }
            else RegIo.DeleteValue(op.Key, op.Name);
        }
        catch { if (entry != null) RegistryBackup.Remove(entry); throw; }
        return true;
    }
}
