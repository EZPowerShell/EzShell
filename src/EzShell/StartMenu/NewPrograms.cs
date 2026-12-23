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

    /// <summary>Takes in a finished app index.</summary>
    public void Update(IndexSnapshot snapshot)
    {
        // Without the Store part of the index, those programs would all look new the next time it works.
        if (!snapshot.CanCheckAppsFolder) return;
        Load();
        if (Merge(ref _known, snapshot.Apps.Select(a => a.Path), DateTime.UtcNow)) Save();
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

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<Dictionary<string, DateTime?>>(SafeFile.Read(FilePath)) is { } saved)
            {
                _known = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (path, since) in saved) _known[path] = since;
            }
        }
        catch (Exception ex) { Log.Warn($"Could not read programs.json: {ex.Message}"); }
    }

    /// <summary>In the background, one after the other: another program may have the file open.</summary>
    private void Save()
    {
        string json = JsonSerializer.Serialize(_known);
        _saving = _saving.ContinueWith(_ =>
        {
            try { SafeFile.Write(FilePath, json); }
            catch (Exception ex) { Log.Warn($"Could not save programs.json: {ex.Message}"); }
        }, TaskScheduler.Default);
    }
}
