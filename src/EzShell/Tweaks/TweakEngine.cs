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
    /// <summary>Desired registry state for the given settings; no ops while the setting is null.</summary>
    public required Func<AppSettings, List<Op>> Ops { get; init; }
    /// <summary>Reads the current Windows state into the settings (always sets a non-null value).</summary>
    public required Action<AppSettings> Capture { get; init; }
}

/// <summary>
/// The few Windows values EzShell can change: File Explorer options Windows has no switch for. Windows is the
/// source of truth: nothing here runs at startup. The settings window reads the live state when it opens
/// (<see cref="CaptureCurrentState"/>) and writes only what the user switches there (<see cref="ApplyAll"/>).
/// Every value is backed up before EzShell first changes it, so it can be put back (<see cref="RestoreAll"/>).
/// </summary>
public static class TweakEngine
{
    private const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string ClassicMenuRoot = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string PinnedValue = "System.IsPinnedToNameSpaceTree";

    private static readonly object Gate = new();

    private static List<Op> One(Op op) => new() { op };

    private static List<Op> None() => new();

    /// <summary>Hide = pin flag 0; show = remove the value (Windows' default). Null = leave Windows alone.</summary>
    private static List<Op> Pinned(string clsid, bool? hide) => hide switch
    {
        true => One(Op.Dword(clsid, PinnedValue, 0)),
        false => One(Op.Delete(clsid, PinnedValue)),
        null => None(),
    };

    private static readonly List<Tweak> Tweaks = BuildTweaks();

    private static List<Tweak> BuildTweaks() => new()
    {
        new Tweak
        {
            Id = "explorer.classicmenu", Name = "Classic context menu", NeedsRestart = true,
            Ops = s => s.Explorer.ClassicContextMenu switch
            {
                true => One(new Op(OpType.Set, ClassicMenuRoot + @"\InprocServer32", "", RegistryValueKind.String, "", ClassicMenuRoot)),
                false => One(new Op(OpType.DeleteTree, ClassicMenuRoot, BackupRoot: ClassicMenuRoot)),
                null => None(),
            },
            Capture = s => s.Explorer.ClassicContextMenu = RegIo.KeyExists(ClassicMenuRoot + @"\InprocServer32"),
        },
        new Tweak
        {
            Id = "explorer.hidehome", Name = "Hide Home in navigation pane", NeedsRestart = true,
            Ops = s => Pinned(HomeClsid, s.Explorer.HideHomeInNavPane),
            Capture = s => s.Explorer.HideHomeInNavPane = RegIo.GetDword(HomeClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.hidegallery", Name = "Hide Gallery in navigation pane", NeedsRestart = true,
            Ops = s => Pinned(GalleryClsid, s.Explorer.HideGalleryInNavPane),
            Capture = s => s.Explorer.HideGalleryInNavPane = RegIo.GetDword(GalleryClsid, PinnedValue) == 0,
        },
        new Tweak
        {
            Id = "explorer.websearch", Name = "Web search in Start", NeedsRestart = true,
            Also = new[] { (SearchKey, "BingSearchEnabled"), (SearchKey, "CortanaConsent") },
            // HKCU\Software\Policies is read-only for standard users, so use the per-user Search values.
            // When off, only remove values that are 0 (what we write); never delete a user's own non-zero value.
            Ops = s => s.Explorer.DisableWebSearchInStart switch
            {
                true => new List<Op> { Op.Dword(SearchKey, "BingSearchEnabled", 0), Op.Dword(SearchKey, "CortanaConsent", 0) },
                false => new[] { "BingSearchEnabled", "CortanaConsent" }
                    .Where(n => RegIo.GetDword(SearchKey, n) == 0).Select(n => Op.Delete(SearchKey, n)).ToList(),
                null => None(),
            },
            Capture = s => s.Explorer.DisableWebSearchInStart = RegIo.GetDword(SearchKey, "BingSearchEnabled") == 0,
        },
        new Tweak
        {
            Id = "explorer.classicalttab", Name = "Classic Alt+Tab", NeedsRestart = true,
            // 1 = classic grid; absent = modern. Off deletes the value.
            Ops = s => s.Explorer.ClassicAltTab switch
            {
                true => One(Op.Dword(ExplorerKey, "AltTabSettings", 1)),
                false => One(Op.Delete(ExplorerKey, "AltTabSettings")),
                null => None(),
            },
            Capture = s => s.Explorer.ClassicAltTab = RegIo.GetDword(ExplorerKey, "AltTabSettings") == 1,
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
    /// Writes each tweak whose setting is non-null and differs from the registry (null = leave Windows alone).
    /// Never throws.
    /// </summary>
    public static ApplyResult ApplyAll(AppSettings settings, bool restartExplorerIfNeeded)
    {
        var result = new ApplyResult();
        lock (Gate)
        {
            foreach (var t in Tweaks)
            {
                try
                {
                    bool changed = false;
                    foreach (var op in t.Ops(settings))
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
                        $"{t.Name}: couldn't change — Windows blocks this value, so it stays as Windows has it"));
                }
                catch (Exception ex)
                {
                    Log.Error($"Tweak '{t.Id}' failed", ex);
                    result.Failures.Add(new TweakFailure(t.Id, t.Name, $"{t.Name}: couldn't change ({ex.Message})"));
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
    public static void RestoreAll()
    {
        try
        {
            int count;
            lock (Gate) count = RegistryBackup.RestoreAll();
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
    /// Reverts only the values EzShell backed up for the current tweaks ("Reset this page"), then restarts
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
                    var (values, trees) = KeysOf(t);
                    int n = RegistryBackup.RevertMatching(e => e.Type == "tree"
                        ? trees.Contains(e.Key)
                        : values.Contains(e.Key + "\\" + e.Name));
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
                var probe = new AppSettings();
                probe.Explorer.ClassicContextMenu = on;
                probe.Explorer.HideHomeInNavPane = on;
                probe.Explorer.HideGalleryInNavPane = on;
                probe.Explorer.DisableWebSearchInStart = on;
                probe.Explorer.ClassicAltTab = on;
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
