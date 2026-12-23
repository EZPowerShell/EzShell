using System.IO;
using System.Text.Json;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>One program launched through the menu.</summary>
internal sealed class RecentItem
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public DateTime LastUsed { get; set; }
}

/// <summary>
/// Tracks launches made through the menu in %AppData%\EzShell\recent.json.
/// Safe from any thread (a program on a server is started off the UI thread); saving happens on the thread pool.
/// </summary>
internal sealed class RecentPrograms
{
    private static string FilePath => System.IO.Path.Combine(AppSettings.DataDir, "recent.json");
    private readonly object _gate = new();
    private List<RecentItem> _items = new();

    public void Load()
    {
        List<RecentItem> loaded = new();
        try
        {
            if (File.Exists(FilePath))
                loaded = JsonSerializer.Deserialize<List<RecentItem>>(SafeFile.Read(FilePath)) ?? new();
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read recent.json: {ex.Message}");
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
            loaded = new();
        }
        // A hand-edited or damaged file can hold null entries, duplicates or nonsense counts.
        var merged = new Dictionary<string, RecentItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in loaded)
        {
            if (i == null || string.IsNullOrWhiteSpace(i.Path)) continue;
            i.Name ??= "";
            if (i.Count < 0) i.Count = 0;
            if (merged.TryGetValue(i.Path, out var prev))
            {
                prev.Count += i.Count;
                if (i.LastUsed > prev.LastUsed) prev.LastUsed = i.LastUsed;
            }
            else merged[i.Path] = i;
        }
        lock (_gate) _items = merged.Values.ToList();
    }

    public int CountFor(string path)
    {
        lock (_gate)
        {
            foreach (var i in _items)
                if (string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)) return i.Count;
        }
        return 0;
    }

    public void Record(AppEntry entry)
    {
        if (!entry.CanPin) return; // settings pages, files and typed commands are no programs
        lock (_gate)
        {
            var item = _items.FirstOrDefault(i => string.Equals(i.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                item = new RecentItem { Path = entry.Path, Name = entry.Name };
                _items.Add(item);
            }
            item.Name = entry.Name;
            item.Count++;
            item.LastUsed = DateTime.UtcNow;
            if (_items.Count > 200)
                _items = _items.OrderByDescending(Score).Take(150).ToList();
        }
        SaveAsync();
    }

    public void Remove(string path)
    {
        lock (_gate)
            _items.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        SaveAsync();
    }

    /// <summary>Most frequently and recently used items, excluding the given paths.</summary>
    public List<RecentItem> Top(int n, ISet<string> exclude)
    {
        lock (_gate)
        {
            return _items
                .Where(i => !exclude.Contains(i.Path))
                .OrderByDescending(Score)
                .Take(Math.Max(0, n))
                .ToList();
        }
    }

    private long _saveSeq;
    private long _savedSeq;
    /// <summary>For the file. Not <see cref="_gate"/>: the menu would wait for it while another program has the file open.</summary>
    private readonly object _saveGate = new();

    private static double Score(RecentItem i)
    {
        double days = Math.Max(0, (DateTime.UtcNow - i.LastUsed).TotalDays);
        return i.Count * Math.Pow(0.5, days / 14.0) + (days < 1 ? 2 : 0);
    }

    private void SaveAsync()
    {
        string json;
        long seq;
        lock (_gate)
        {
            json = JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true });
            seq = ++_saveSeq;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (_saveGate)
                {
                    // Pool threads can run out of order: never overwrite newer data with older.
                    if (seq < _savedSeq) return;
                    SafeFile.Write(FilePath, json);
                    _savedSeq = seq;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not save recent.json: {ex.Message}");
            }
        });
    }
}
