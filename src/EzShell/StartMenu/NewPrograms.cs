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
    /// <summary>More than this at once is not an installation but a changed PC (new language, moved profile...).</summary>
    internal const int MaxAtOnce = 25;

    private static string FilePath => Path.Combine(AppSettings.DataDir, "programs.json");

    /// <summary>Program path -> when it appeared; null = not new (any more).</summary>
    private Dictionary<string, DateTime?>? _known;
    private bool _loaded;

    public bool IsNew(string path) =>
        _known != null && _known.TryGetValue(path, out var since) && since is { } t && DateTime.UtcNow - t < MarkFor;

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
        known ??= new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        var unseen = new List<string>();
        foreach (var p in paths)
            if (!known.ContainsKey(p)) unseen.Add(p);
        DateTime? since = first || unseen.Count > MaxAtOnce ? null : now;
        foreach (var p in unseen) known[p] = since;
        return unseen.Count > 0;
    }

    public void MarkStarted(string path)
    {
        if (_known == null || !_known.TryGetValue(path, out var since) || since == null) return;
        _known[path] = null;
        Save();
    }

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<Dictionary<string, DateTime?>>(File.ReadAllText(FilePath)) is { } saved)
                _known = new Dictionary<string, DateTime?>(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { Log.Warn($"Could not read programs.json: {ex.Message}"); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_known));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Warn($"Could not save programs.json: {ex.Message}"); }
    }
}
