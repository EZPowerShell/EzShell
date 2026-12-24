using System.IO;
using System.Text.Json;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Remembers which programs have been seen (%AppData%\EzShell\programs.json), so newly installed ones can be marked
/// until they are started once. UI thread only.
/// </summary>
internal sealed class NewPrograms
{
    private static readonly TimeSpan MarkFor = TimeSpan.FromDays(14);
    /// <summary>More than this at once is no installation but a changed PC (another language, a moved profile...).</summary>
    internal const int MaxAtOnce = 25;

    private static string FilePath => Path.Combine(AppSettings.DataDir, "programs.json");

    /// <summary>Program path and when it appeared; null = not new (any more).</summary>
    private Dictionary<string, DateTime?>? _known;
    private bool _loaded;
    private Task _saving = Task.CompletedTask;

    public bool IsNew(string path) => IsNew(_known, path, DateTime.UtcNow);

    internal static bool IsNew(Dictionary<string, DateTime?>? known, string path, DateTime now) =>
        known != null && known.TryGetValue(path, out var since) && since is { } t && now - t < MarkFor;

    /// <summary>Takes in a finished app index. False: another program has the file open, so try again later.</summary>
    public bool Update(IndexSnapshot snapshot)
    {
        // Without the Store part of the index, those programs would all look new the next time it works.
        if (!snapshot.CanCheckAppsFolder) return true;
        if (!Load()) return false;
        if (Merge(ref _known, snapshot.Apps.Select(a => a.Path), DateTime.UtcNow)) Save();
        return true;
    }

    /// <summary>
    /// While the setting is off: keeps no list. Switched on again, what was installed in the meantime is not new.
    /// </summary>
    public void Forget()
    {
        if (_loaded && _known == null) return;
        _loaded = true;
        _known = null;
        InBackground("delete", () => SafeFile.Delete(FilePath));
    }

    /// <summary>Adds unseen paths; the very first list, and a flood, only become known. True if anything changed.</summary>
    internal static bool Merge(ref Dictionary<string, DateTime?>? known, IEnumerable<string> paths, DateTime now)
    {
        bool first = known == null;
        var seen = known ??= new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        var unseen = paths.Where(p => !seen.ContainsKey(p)).ToList();
        DateTime? since = first || unseen.Count > MaxAtOnce ? null : now;
        foreach (var p in unseen) known[p] = since;
        return unseen.Count > 0;
    }

    /// <summary>True if the program was marked until now.</summary>
    public bool MarkStarted(string path)
    {
        if (_known == null || !IsNew(path)) return false;
        _known[path] = null;
        Save();
        return true;
    }

    private bool Load()
    {
        if (_loaded) return true;
        try
        {
            // Without waiting for a lock: the menu is about to open.
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<Dictionary<string, DateTime?>>(SafeFile.Read(FilePath, seconds: 0)) is { } saved)
            {
                _known = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (path, since) in saved) _known[path] = since;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read programs.json yet: {ex.Message}");
            return false;
        }
        catch (Exception ex) { Log.Warn($"programs.json is damaged and starts over: {ex.Message}"); }
        return _loaded = true;
    }

    private void Save()
    {
        string json = JsonSerializer.Serialize(_known);
        InBackground("save", () => SafeFile.Write(FilePath, json));
    }

    /// <summary>One after the other: another program may have the file open.</summary>
    private void InBackground(string what, Action action) => _saving = _saving.ContinueWith(_ =>
    {
        try { action(); }
        catch (Exception ex) { Log.Warn($"Could not {what} programs.json: {ex.Message}"); }
    }, TaskScheduler.Default);
}
