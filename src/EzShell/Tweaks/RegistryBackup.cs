using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.Tweaks;

/// <summary>
/// Set writes a value. Unset takes it away again: it puts back what was there before EzShell's first change and,
/// if that is the same "on" state, removes it. A value that isn't "on" is somebody else's and stays.
/// </summary>
internal enum OpType { Set, Unset }

/// <summary>
/// One desired registry change: a value, or (<see cref="ClassKey"/>) a COM class that is switched off for this
/// user with an empty InprocServer32. All keys are relative to HKCU.
/// </summary>
internal sealed record Op(OpType Type, string Key, string Name = "", RegistryValueKind Kind = RegistryValueKind.DWord,
    object? Data = null, string? ClassKey = null)
{
    public static Op Dword(string key, string name, int value) => new(OpType.Set, key, name, RegistryValueKind.DWord, value);
    public static Op UnsetDword(string key, string name, int value) => new(OpType.Unset, key, name, RegistryValueKind.DWord, value);
    public static Op BlockClass(string clsid) => new(OpType.Set, clsid + RegIo.ServerSubKey, "", RegistryValueKind.String, "", clsid);
    public static Op UnblockClass(string clsid) => new(OpType.Unset, clsid + RegIo.ServerSubKey, "", RegistryValueKind.String, "", clsid);
}

internal static class RegIo
{
    public const string ServerSubKey = @"\InprocServer32";

    /// <summary>True when an empty InprocServer32 stops Windows from loading this COM class for the user.</summary>
    public static bool IsClassBlocked(string clsid) =>
        KeyExists(clsid + ServerSubKey)
        && !(TryRead(clsid + ServerSubKey, "", out _, out var server) && server is string { Length: > 0 });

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

    public static void DeleteKeyIfEmpty(string key)
    {
        bool empty;
        using (var k = Registry.CurrentUser.OpenSubKey(key))
            empty = k != null && k.ValueCount == 0 && k.SubKeyCount == 0;
        if (empty) DeleteTree(key);
    }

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
            // The same in every country: Windows hands out a large DWORD as a number below zero, and some countries
            // write the minus sign their own way. Read in another one, the value couldn't be put back.
            case RegistryValueKind.DWord: v.Data = Convert.ToInt32(data).ToString(CultureInfo.InvariantCulture); break;
            case RegistryValueKind.QWord: v.Data = Convert.ToInt64(data).ToString(CultureInfo.InvariantCulture); break;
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
        RegistryValueKind.DWord => checked((int)Number(Data)),
        RegistryValueKind.QWord => Number(Data),
        RegistryValueKind.MultiString => Multi ?? Array.Empty<string>(),
        RegistryValueKind.Binary or RegistryValueKind.None or RegistryValueKind.Unknown =>
            Convert.FromBase64String(Data ?? ""),
        _ => Data ?? "",
    };

    /// <summary>
    /// A saved whole number. Older versions wrote one below zero the way the country of that moment does: with
    /// U+2212 for the minus sign, or with a mark for the reading direction before it.
    /// </summary>
    private static long Number(string? text) =>
        long.Parse((text ?? "0").Replace('\u2212', '-').Replace("\u200E", "").Replace("\u200F", "").Replace("\u061C", ""),
            NumberStyles.Integer, CultureInfo.InvariantCulture);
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

    /// <summary>The last write failed: the file still has entries that were already put back.</summary>
    [JsonIgnore]
    public bool Unsaved { get; set; }
}

/// <summary>The saved original values can't be read or written. The message completes "because …".</summary>
internal sealed class BackupException(string message, bool damaged, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The files are there but unusable; otherwise trying again later may work.</summary>
    public bool Damaged { get; } = damaged;
}

/// <summary>
/// What a restore did. NotForgotten: the values are back, but the saved originals couldn't be removed, so a later
/// restore would bring them back once more.
/// </summary>
public sealed record RestoreResult(int Restored, int Failed, string? Problem = null, bool NotForgotten = false)
{
    /// <summary>Nothing EzShell changed is left behind.</summary>
    public bool Complete => Failed == 0 && Problem == null && !NotForgotten;

    /// <summary>What to tell the user when it isn't complete, else null.</summary>
    public string? Message => Problem != null ? L.F("Windows settings weren't put back. {0}", Problem)
        : Failed == 1 ? L.T("One Windows setting couldn't be put back. EzShell still has the saved value, so you can try again.")
        : Failed > 1 ? L.F("{0} Windows settings couldn't be put back. EzShell still has the saved values, so you can try again.", Failed)
        : NotForgotten ? L.T("Your Windows settings were put back, but another program is using EzShell's saved copy of the old values. Restore again in a moment to remove it.")
        : null;

    public RestoreResult Add(RestoreResult other) =>
        new(Restored + other.Restored, Failed + other.Failed, Problem ?? other.Problem, NotForgotten || other.NotForgotten);
}

/// <summary>
/// Records the original state of every registry item EzShell touches, once, in backup.json. It's the only way back
/// to the user's own values, so there is a second, identical file, and a damaged backup is an error, never an
/// empty one: the next write would record already-changed values as the originals.
/// </summary>
internal static class RegistryBackup
{
    private static readonly object Gate = new();
    private static BackupFile? _file;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(AppSettings.DataDir, "backup.json");
    private static string CopyPath => Path.Combine(AppSettings.DataDir, "backup.copy.json");
    /// <summary>
    /// While this file exists, the copy is out of date and never used: it can be locked while backup.json changes, and
    /// restoring from it would undo things the user did since.
    /// </summary>
    private static string OutdatedPath => Path.Combine(AppSettings.DataDir, "backup.copy.outdated");

    private static BackupFile Load()
    {
        if (_file != null) return _file;
        try
        {
            bool any = false;
            foreach (var path in new[] { FilePath, CopyPath })
            {
                if (!File.Exists(path) || (path == CopyPath && File.Exists(OutdatedPath))) continue;
                any = true;
                if ((_file = Parse(SafeFile.Read(path))) != null) return _file;
                Log.Warn($"{path} is damaged");
            }
            if (!any) return _file = new BackupFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not read backup.json", ex);
            throw new BackupException(L.T("Another program is using EzShell's saved copy of the original values."), damaged: false, ex);
        }
        throw new BackupException(L.T("EzShell's saved copy of the original values is damaged."), damaged: true);
    }

    /// <summary>Null when the text isn't a complete backup.</summary>
    internal static BackupFile? Parse(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<BackupFile>(json, Json);
            return file?.Entries != null && file.Entries.All(e => !string.IsNullOrEmpty(e?.Key)) ? file : null;
        }
        catch (JsonException) { return null; }
    }

    private static void Save()
    {
        var json = JsonSerializer.Serialize(_file, Json);
        _file!.Unsaved = true;
        MarkCopyOutdated();
        SafeFile.Write(FilePath, json);
        _file.Unsaved = false;
        try
        {
            SafeFile.Write(CopyPath, json);
            SafeFile.Delete(OutdatedPath);
        }
        catch (Exception ex) { Log.Error("Could not write the second copy of backup.json", ex); }
    }

    private static void MarkCopyOutdated()
    {
        if (!File.Exists(OutdatedPath)) SafeFile.Write(OutdatedPath, "");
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
        catch (Exception ex)
        {
            _file!.Entries.Remove(e);
            throw new BackupException(L.T("EzShell couldn't save the original value first."), damaged: false, ex);
        }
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
    /// Restores one value (or, for "tree", one key) to its recorded original and forgets the record. Returns false,
    /// and touches nothing, when EzShell never changed it.
    /// </summary>
    public static bool Revert(string type, string key, string name)
    {
        lock (Gate)
        {
            var e = Find(type, key, name);
            if (e == null) return false;
            RestoreEntry(e);
            Load().Entries.Remove(e);
            // The registry is already restored; a failed save must not make the tweak look failed.
            try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); }
            return true;
        }
    }

    /// <summary>Restores and forgets every entry matching the predicate (newest first); entries that fail to restore are kept.</summary>
    public static RestoreResult RevertMatching(Func<BackupEntry, bool> match)
    {
        lock (Gate)
        {
            var hits = Load().Entries.Where(match).ToList();
            if (hits.Count == 0 && !Load().Unsaved) return new RestoreResult(0, 0);
            hits.Reverse();
            int done = 0;
            foreach (var e in hits)
            {
                try { RestoreEntry(e); Load().Entries.Remove(e); done++; }
                catch (Exception ex) { Log.Error($"Restore of {e.Key}\\{e.Name} failed", ex); }
            }
            bool saved = true;
            try { Save(); } catch (Exception ex) { Log.Error("Could not update backup.json", ex); saved = false; }
            return new RestoreResult(done, hits.Count - done, NotForgotten: !saved);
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
    /// Puts everything back and deletes backup.json. What couldn't be restored stays recorded, so a later restore can
    /// retry it. A damaged backup is set aside, so EzShell can start over with the values Windows has now.
    /// </summary>
    public static RestoreResult RestoreAll()
    {
        lock (Gate)
        {
            RestoreResult result;
            try { result = RevertMatching(_ => true); }
            catch (BackupException ex) when (ex.Damaged)
            {
                foreach (var path in new[] { FilePath, CopyPath })
                {
                    try { if (File.Exists(path)) File.Move(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); }
                    catch (Exception mv) { Log.Error("Could not set aside " + path, mv); }
                }
                return new RestoreResult(0, 0, ex.Message);
            }
            if (result.Failed > 0) return result;
            bool gone = DeleteFiles();
            _file = gone ? null : new BackupFile();
            return result with { NotForgotten = !gone };
        }
    }

    /// <summary>Returns false when a file stayed behind that a later start would take for the current backup.</summary>
    private static bool DeleteFiles()
    {
        bool TryDelete(string path)
        {
            try { SafeFile.Delete(path); return true; }
            catch (Exception ex) { Log.Error("Could not delete " + path, ex); return false; }
        }
        bool IsEmpty(string path)
        {
            try { return Parse(SafeFile.Read(path))?.Entries.Count == 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        try { if (File.Exists(CopyPath)) MarkCopyOutdated(); }
        catch (Exception ex) { Log.Error("Could not write " + OutdatedPath, ex); }
        bool gone = TryDelete(FilePath) || IsEmpty(FilePath);
        // The mark goes last, and only with the copy. A copy that stays behind with its mark does no harm.
        if (TryDelete(CopyPath)) TryDelete(OutdatedPath);
        return gone && (!File.Exists(CopyPath) || File.Exists(OutdatedPath));
    }

    private static void RestoreEntry(BackupEntry e)
    {
        if (e.Type == "tree")
        {
            if (e.Existed && e.Keys == null) throw new InvalidDataException("The saved key is missing from the backup.");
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

        if (e.Existed)
        {
            if (e.Value == null) throw new InvalidDataException("The saved value is missing from the backup.");
            bool same = RegIo.TryRead(e.Key, e.Name, out var kind, out var data)
                        && RegIo.ValuesEqual(kind, data, e.Value.ValueKind, e.Value.ToData());
            if (!same) RegIo.Write(e.Key, e.Name, e.Value.ValueKind, e.Value.ToData());
        }
        else
        {
            RegIo.DeleteValue(e.Key, e.Name);
            if (!e.KeyExisted) RegIo.DeleteKeyIfEmpty(e.Key);
        }
    }
}
