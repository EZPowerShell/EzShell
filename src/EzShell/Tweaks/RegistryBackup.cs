using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.Tweaks;

/// <summary>Revert = put back the value's original state if (and only if) EzShell changed it; otherwise leave it alone.</summary>
internal enum OpType { Set, DeleteValue, DeleteTree, Revert }

/// <summary>One desired registry change. All keys are relative to HKCU.</summary>
internal sealed record Op(OpType Type, string Key, string Name = "", RegistryValueKind Kind = RegistryValueKind.DWord,
    object? Data = null, string? BackupRoot = null)
{
    public static Op Dword(string key, string name, int value) => new(OpType.Set, key, name, RegistryValueKind.DWord, value);
    public static Op Delete(string key, string name) => new(OpType.DeleteValue, key, name);
    public static Op Revert(string key, string name) => new(OpType.Revert, key, name);
    public static Op Tree(string key) => new(OpType.DeleteTree, key);
}

internal static class RegIo
{
    public static bool KeyExists(string key)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k != null;
    }

    public static bool TryRead(string key, string name, out RegistryValueKind kind, out object? data)
    {
        kind = RegistryValueKind.Unknown; data = null;
        using var k = Registry.CurrentUser.OpenSubKey(key);
        if (k == null) return false;
        if (!k.GetValueNames().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) return false;
        kind = k.GetValueKind(name);
        data = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return true;
    }

    public static int? GetDword(string key, string name)
    {
        try
        {
            if (TryRead(key, name, out var kind, out var data) && kind == RegistryValueKind.DWord && data is int i) return i;
        }
        catch (Exception ex) { Log.Warn($"Read {key}\\{name} failed: {ex.Message}"); }
        return null;
    }

    public static void Write(string key, string name, RegistryValueKind kind, object data)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, true)
            ?? throw new IOException("Could not open key " + key);
        k.SetValue(name, data, kind);
    }

    public static void DeleteValue(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key, true);
        k?.DeleteValue(name, false);
    }

    public static void DeleteTree(string key) => Registry.CurrentUser.DeleteSubKeyTree(key, false);

    public static bool ValuesEqual(RegistryValueKind k1, object? d1, RegistryValueKind k2, object? d2)
    {
        if (k1 != k2) return false;
        switch (k1)
        {
            case RegistryValueKind.DWord:
            case RegistryValueKind.QWord:
                try { return Convert.ToInt64(d1) == Convert.ToInt64(d2); } catch { return false; }
            case RegistryValueKind.Binary:
                return d1 is byte[] a && d2 is byte[] b && a.AsSpan().SequenceEqual(b);
            case RegistryValueKind.MultiString:
                return d1 is string[] x && d2 is string[] y && x.SequenceEqual(y);
            default:
                return string.Equals(d1 as string, d2 as string, StringComparison.Ordinal);
        }
    }
}

public sealed class ValueSnap
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "DWord";
    public string? Data { get; set; }
    public string[]? Multi { get; set; }

    internal static ValueSnap From(string name, RegistryValueKind kind, object? data)
    {
        var v = new ValueSnap { Name = name, Kind = kind.ToString() };
        switch (kind)
        {
            case RegistryValueKind.DWord: v.Data = Convert.ToInt32(data).ToString(); break;
            case RegistryValueKind.QWord: v.Data = Convert.ToInt64(data).ToString(); break;
            case RegistryValueKind.MultiString: v.Multi = data as string[] ?? Array.Empty<string>(); break;
            case RegistryValueKind.Binary:
            case RegistryValueKind.None:
            case RegistryValueKind.Unknown: v.Data = Convert.ToBase64String(data as byte[] ?? Array.Empty<byte>()); break;
            default: v.Data = data as string ?? ""; break;
        }
        return v;
    }

    internal RegistryValueKind ValueKind => Enum.TryParse<RegistryValueKind>(Kind, out var k) ? k : RegistryValueKind.String;

    internal object ToData() => ValueKind switch
    {
        RegistryValueKind.DWord => int.Parse(Data ?? "0"),
        RegistryValueKind.QWord => long.Parse(Data ?? "0"),
        RegistryValueKind.MultiString => Multi ?? Array.Empty<string>(),
        RegistryValueKind.Binary or RegistryValueKind.None or RegistryValueKind.Unknown =>
            Convert.FromBase64String(Data ?? ""),
        _ => Data ?? "",
    };
}

public sealed class KeySnap
{
    public string Path { get; set; } = "";
    public List<ValueSnap> Values { get; set; } = new();
}

public sealed class BackupEntry
{
    public string Type { get; set; } = "value"; // "value" | "tree"
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    public bool KeyExisted { get; set; }
    public ValueSnap? Value { get; set; }
    public List<KeySnap>? Keys { get; set; }
}

public sealed class BackupFile
{
    public List<BackupEntry> Entries { get; set; } = new();
}

/// <summary>Records the original state of every registry item EzShell touches, once, in backup.json.</summary>
internal static class RegistryBackup
{
    private static readonly object Gate = new();
    private static BackupFile? _file;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(AppSettings.DataDir, "backup.json");
    /// <summary>The file as it was before the last change; used when the main one is damaged.</summary>
    private static string PreviousPath => FilePath + ".bak";

    /// <summary>True when recorded originals were lost: the backup is damaged and there was no usable previous copy.</summary>
    private static bool _lost;

    private static BackupFile Load()
    {
        if (_file != null) return _file;
        string? json;
        // A file that stays locked is not an empty one: treating it so would record already-tweaked values as the
        // "originals" on the next write. ReadAllText throws then, which fails this call; the next one retries.
        try { json = DurableFile.ReadAllText(FilePath); }
        catch (Exception ex) { Log.Error("Could not read backup.json", ex); throw; }
        if (json != null && (_file = Parse(json)) != null) return _file;

        if (json != null)
        {
            Log.Error("backup.json is corrupt");
            // Keep the unreadable file for manual recovery instead of silently overwriting it on the next Save.
            try { File.Move(FilePath, FilePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); }
            catch (Exception mv) { Log.Error("Could not set aside corrupt backup.json", mv); }
        }
        // Also when the main file is missing: an interrupted File.Replace can leave only the previous copy.
        var previous = DurableFile.ReadAllText(PreviousPath);
        _file = previous == null ? null : Parse(previous);
        if (_file != null) Log.Warn("Using the previous copy of backup.json");
        else if (json != null || previous != null) _lost = true;
        return _file ??= new BackupFile();
    }

    internal static BackupFile? Parse(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<BackupFile>(json, Json);
            return file?.Entries == null ? null : file;
        }
        catch (JsonException) { return null; }
    }

    private static void Save()
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        DurableFile.WriteAllText(FilePath, JsonSerializer.Serialize(_file, Json), PreviousPath);
    }

    private static BackupEntry? Find(string type, string key, string name) =>
        Load().Entries.FirstOrDefault(e => e.Type == type
            && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Records the original state of a value (first time only). Returns the new entry, or null if one existed.</summary>
    public static BackupEntry? EnsureValue(string key, string name)
    {
        lock (Gate)
        {
            if (Find("value", key, name) != null) return null;
            var e = new BackupEntry { Type = "value", Key = key, Name = name, KeyExisted = RegIo.KeyExists(key) };
            if (RegIo.TryRead(key, name, out var kind, out var data))
            {
                e.Existed = true;
                e.Value = ValueSnap.From(name, kind, data);
            }
            AddAndSave(e);
            return e;
        }
    }

    /// <summary>Adds an entry and persists it; if saving fails the entry is dropped so no write happens without a backup.</summary>
    private static void AddAndSave(BackupEntry e)
    {
        Load().Entries.Add(e);
        try { Save(); }
        catch { _file!.Entries.Remove(e); throw; }
    }

    public static BackupEntry? EnsureTree(string key)
    {
        lock (Gate)
        {
            if (Find("tree", key, "") != null) return null;
            var e = new BackupEntry { Type = "tree", Key = key, Existed = RegIo.KeyExists(key) };
            if (e.Existed)
            {
                e.Keys = new List<KeySnap>();
                using var root = Registry.CurrentUser.OpenSubKey(key);
                if (root != null) Snapshot(root, "", e.Keys);
            }
            AddAndSave(e);
            return e;
        }
    }

    private static void Snapshot(RegistryKey k, string rel, List<KeySnap> into)
    {
        var ks = new KeySnap { Path = rel };
        foreach (var n in k.GetValueNames())
        {
            var kind = k.GetValueKind(n);
            ks.Values.Add(ValueSnap.From(n, kind, k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
        }
        into.Add(ks);
        foreach (var sub in k.GetSubKeyNames())
        {
            using var sk = k.OpenSubKey(sub);
            if (sk != null) Snapshot(sk, rel.Length == 0 ? sub : rel + "\\" + sub, into);
        }
    }

    /// <summary>
    /// Restores one value to its recorded original and forgets the record. Returns false (and touches nothing)
    /// when EzShell never changed that value, so a choice the user made themselves is never overridden.
    /// </summary>
    public static bool RevertValue(string key, string name)
    {
        lock (Gate)
        {
            var e = Find("value", key, name);
            if (e == null) return false;
            RestoreEntry(e);
            Load().Entries.Remove(e);
            // The registry is already restored; a failed save must not make the tweak look failed.
            try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
            return true;
        }
    }

    /// <summary>
    /// Restores and forgets every entry matching the predicate (newest first); entries that fail to restore are kept.
    /// Returns the number restored.
    /// </summary>
    public static int RevertMatching(Func<BackupEntry, bool> match)
    {
        lock (Gate)
        {
            var hits = Load().Entries.Where(match).ToList();
            if (hits.Count == 0) return 0;
            hits.Reverse();
            int done = 0;
            foreach (var e in hits)
            {
                try { RestoreEntry(e); Load().Entries.Remove(e); done++; }
                catch (Exception ex) { Log.Error($"Restore of {e.Key}\\{e.Name} failed", ex); }
            }
            try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
            return done;
        }
    }

    /// <summary>Drops an entry whose write never happened.</summary>
    public static void Remove(BackupEntry e)
    {
        lock (Gate)
        {
            try { Load().Entries.Remove(e); Save(); }
            catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
        }
    }

    /// <summary>
    /// Forgets every matching entry whose value in Windows is its original again. Kept, it would make a later
    /// restore or uninstall override whatever the user chose with another tool in the meantime.
    /// </summary>
    public static void DropRestored(Func<BackupEntry, bool> match)
    {
        lock (Gate)
        {
            var done = Load().Entries.Where(e => match(e) && IsOriginal(e)).ToList();
            if (done.Count == 0) return;
            foreach (var e in done)
            {
                if (e.Type != "tree") RemoveKeyWeCreated(e);
                _file!.Entries.Remove(e);
            }
            // An entry that stays in the file only restores a value that is already right.
            try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
        }
    }

    /// <summary>True when EzShell changed something matching and it still differs from its original.</summary>
    public static bool Any(Func<BackupEntry, bool> match)
    {
        lock (Gate) return Load().Entries.Any(match);
    }

    private static bool IsOriginal(BackupEntry e)
    {
        if (e.Type == "tree")
        {
            if (!RegIo.KeyExists(e.Key)) return !e.Existed;
            if (!e.Existed || e.Keys == null) return false;
            var live = new List<KeySnap>();
            using (var root = Registry.CurrentUser.OpenSubKey(e.Key))
                if (root != null) Snapshot(root, "", live);
            return SameTree(e.Keys, live);
        }
        bool exists = RegIo.TryRead(e.Key, e.Name, out var kind, out var data);
        if (!e.Existed || e.Value == null) return !exists;
        return exists && RegIo.ValuesEqual(kind, data, e.Value.ValueKind, e.Value.ToData());
    }

    /// <summary>Same keys and values, in any order (the registry doesn't promise one).</summary>
    internal static bool SameTree(List<KeySnap> a, List<KeySnap> b)
    {
        static HashSet<string> Flatten(List<KeySnap> keys)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in keys)
            {
                string path = k.Path.ToUpperInvariant();
                set.Add(path);
                foreach (var v in k.Values)
                    set.Add(string.Join('\0', path, v.Name.ToUpperInvariant(), v.Kind, v.Data, string.Join('\u0001', v.Multi ?? Array.Empty<string>())));
            }
            return set;
        }
        return Flatten(a).SetEquals(Flatten(b));
    }

    /// <summary>
    /// Puts everything back and deletes backup.json. Returns how many entries there were, and whether all of them
    /// were restored (false too when the backup itself was damaged, so nobody can tell).
    /// </summary>
    public static (int Count, bool Complete) RestoreAll()
    {
        lock (Gate)
        {
            var entries = Load().Entries.ToList();
            entries.Reverse();
            var failed = new List<BackupEntry>();
            foreach (var e in entries)
            {
                try { RestoreEntry(e); }
                catch (Exception ex) { failed.Add(e); Log.Error($"Restore of {e.Key}\\{e.Name} failed", ex); }
            }
            if (failed.Count == 0)
            {
                // The previous copy first: left behind on its own, it would be taken for the current backup.
                try { File.Delete(PreviousPath); File.Delete(FilePath); }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) { Log.Error("Could not delete backup.json", ex); }
                _file = null;
            }
            else
            {
                // Keep what couldn't be restored (in original order) so a later restore can retry it.
                failed.Reverse();
                Load().Entries = failed;
                try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
            }
            bool complete = failed.Count == 0 && !_lost;
            _lost = false; // reported once; the damaged file stays next to backup.json
            return (entries.Count, complete);
        }
    }

    private static void RestoreEntry(BackupEntry e)
    {
        if (e.Type == "tree")
        {
            RegIo.DeleteTree(e.Key);
            if (e.Existed && e.Keys != null)
            {
                foreach (var ks in e.Keys)
                {
                    var path = ks.Path.Length == 0 ? e.Key : e.Key + "\\" + ks.Path;
                    using var k = Registry.CurrentUser.CreateSubKey(path, true);
                    if (k == null) continue;
                    foreach (var v in ks.Values) k.SetValue(v.Name, v.ToData(), v.ValueKind);
                }
            }
            return;
        }

        if (e.Existed && e.Value != null)
        {
            bool same = RegIo.TryRead(e.Key, e.Name, out var kind, out var data)
                        && RegIo.ValuesEqual(kind, data, e.Value.ValueKind, e.Value.ToData());
            if (!same) RegIo.Write(e.Key, e.Name, e.Value.ValueKind, e.Value.ToData());
        }
        else
        {
            RegIo.DeleteValue(e.Key, e.Name);
            RemoveKeyWeCreated(e);
        }
    }

    /// <summary>Removes the key EzShell created to hold a value, once nothing is left in it.</summary>
    private static void RemoveKeyWeCreated(BackupEntry e)
    {
        if (e.KeyExisted) return;
        bool empty;
        using (var k = Registry.CurrentUser.OpenSubKey(e.Key))
            empty = k != null && k.ValueCount == 0 && k.SubKeyCount == 0;
        if (empty) RegIo.DeleteTree(e.Key);
    }
}
