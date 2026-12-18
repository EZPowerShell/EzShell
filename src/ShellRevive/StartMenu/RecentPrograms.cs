using System.IO;
using System.Text.Json;
using ShellRevive.Core;

namespace ShellRevive.StartMenu;

/// <summary>One program launched through the menu.</summary>
internal sealed class RecentItem
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public DateTime LastUsed { get; set; }
}

/// <summary>
/// Tracks launches made through the menu in %AppData%\ShellRevive\recent.json.
/// Used from the UI thread; saving happens on the thread pool.
/// </summary>
internal sealed class RecentPrograms
{
    private static string FilePath => System.IO.Path.Combine(AppSettings.DataDir, "recent.json");
    private readonly object _gate = new();
    private List<RecentItem> _items = new();

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                _items = JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read recent.json: {ex.Message}");
            _items = new();
        }
        _items.RemoveAll(i => string.IsNullOrWhiteSpace(i.Path));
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
        if (entry.Kind == AppKind.Setting) return;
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

    private static double Score(RecentItem i)
    {
        double days = Math.Max(0, (DateTime.UtcNow - i.LastUsed).TotalDays);
        return i.Count * Math.Pow(0.5, days / 14.0) + (days < 1 ? 2 : 0);
    }

    private void SaveAsync()
    {
        string json;
        lock (_gate)
            json = JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true });
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (_gate)
                {
                    Directory.CreateDirectory(AppSettings.DataDir);
                    File.WriteAllText(FilePath, json);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not save recent.json: {ex.Message}");
            }
        });
    }
}
