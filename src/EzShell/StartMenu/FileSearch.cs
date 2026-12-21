using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Finds files and folders in the Windows Search index: names first, then document contents. Queries run on the
/// thread pool, one at a time; only the newest text matters. ADODB ships with Windows and is called late-bound
/// (as AppIndex does with the shell), so no package is needed.
/// </summary>
internal sealed class FileSearch
{
    private const string Connection = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';";
    /// <summary>Extra rows are asked for because shortcuts and duplicates are dropped afterwards.</summary>
    private const int Fetch = 24;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(180);
    private const long RetryAfterFailureMs = 5 * 60_000;

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _pause;
    private readonly Action<string, List<AppEntry>> _found;
    private string _wanted = "";
    private bool _running;
    private long _failedTick = -RetryAfterFailureMs;

    /// <param name="found">Called on the UI thread with the searched text and its results.</param>
    public FileSearch(Action<string, List<AppEntry>> found)
    {
        _found = found;
        _pause = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TypingPause };
        _pause.Tick += (_, _) => { _pause.Stop(); RunNext(); };
    }

    /// <summary>Searches for <paramref name="text"/> once typing pauses; an empty text cancels.</summary>
    public void Request(string text)
    {
        _wanted = text;
        _pause.Stop();
        if (text.Trim().Length >= 2) _pause.Start();
    }

    private async void RunNext()
    {
        if (_running || Environment.TickCount64 - _failedTick < RetryAfterFailureMs) return;
        _running = true;
        string text = _wanted;
        try
        {
            var results = await Task.Run(() => Search(text));
            if (text == _wanted) _found(text, results);
        }
        catch (Exception ex)
        {
            // Usually: the Windows Search service is switched off. Don't try again on every key press.
            _failedTick = Environment.TickCount64;
            Log.Warn($"File search is unavailable: {(ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message}");
        }
        finally { _running = false; }
        if (text != _wanted && _wanted.Trim().Length >= 2 && !_pause.IsEnabled) RunNext();
    }

    private static List<AppEntry> Search(string text)
    {
        var results = new List<AppEntry>();
        var type = Type.GetTypeFromProgID("ADODB.Connection") ?? throw new InvalidOperationException("ADODB is missing");
        object connection = Activator.CreateInstance(type)!;
        try
        {
            Set(connection, "ConnectionTimeout", 5);
            Set(connection, "CommandTimeout", 5);
            Call(connection, "Open", Connection);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string column in new[] { "System.FileName", "System.Search.Contents" })
            {
                if (results.Count >= MaxResults || BuildQuery(text, column) is not { } sql) break;
                foreach (var (name, url) in Execute(connection, sql))
                {
                    if (results.Count >= MaxResults) break;
                    if (PathFromUrl(url) is { } path && IsWanted(path) && seen.Add(path))
                        results.Add(new AppEntry(name, path, AppKind.File));
                }
            }
            return results;
        }
        finally
        {
            try { Call(connection, "Close"); } catch { }
            Release(connection);
        }
    }

    public const int MaxResults = 6;

    private static List<(string Name, string Url)> Execute(object connection, string sql)
    {
        var rows = new List<(string, string)>();
        object? set = Call(connection, "Execute", sql);
        if (set == null) return rows;
        try
        {
            if (Get(set, "EOF") is true || Call(set, "GetRows") is not Array data) return rows; // [column, row]
            for (int r = data.GetLowerBound(1); r <= data.GetUpperBound(1); r++)
                if (data.GetValue(data.GetLowerBound(0), r) is string name && data.GetValue(data.GetLowerBound(0) + 1, r) is string url)
                    rows.Add((name, url));
        }
        finally { Release(set); }
        return rows;
    }

    /// <summary>The index query for words that must all start a word in <paramref name="column"/>; null when there are none.</summary>
    internal static string? BuildQuery(string text, string column)
    {
        var words = Words(text);
        if (words.Count == 0) return null;
        string match = string.Join(" AND ", words.Select(w => $"\"{w}*\""));
        return $"SELECT TOP {Fetch.ToString(CultureInfo.InvariantCulture)} System.ItemNameDisplay, System.ItemUrl FROM SystemIndex " +
               $"WHERE scope='file:' AND CONTAINS({column}, '{match}') ORDER BY System.DateModified DESC";
    }

    /// <summary>Letters and digits only: everything else separates words, so nothing typed can change the query.</summary>
    internal static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (char c in text + " ")
        {
            if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                word.Append(c);
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        return words;
    }

    /// <summary>"file:C:/Users/me/a.txt" -> "C:\Users\me\a.txt"; null for anything that is not a file.</summary>
    internal static string? PathFromUrl(string url)
    {
        const string prefix = "file:";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string path = url[prefix.Length..].Replace('/', '\\');
        if (path.StartsWith(@"\\\", StringComparison.Ordinal)) path = path[3..]; // "file:///C:/..."
        return CommandResolver.IsPath(path) ? path : null;
    }

    /// <summary>Shortcuts are already in the program results, and app data is noise.</summary>
    internal static bool IsWanted(string path) =>
        !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
        && !path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
        && !path.Contains(@"\Start Menu\", StringComparison.OrdinalIgnoreCase);

    private static object? Call(object o, string method, params object?[] args) =>
        o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);

    private static object? Get(object o, string property) =>
        o.GetType().InvokeMember(property, BindingFlags.GetProperty, null, o, null);

    private static void Set(object o, string property, object value) =>
        o.GetType().InvokeMember(property, BindingFlags.SetProperty, null, o, new[] { value });

    private static void Release(object? o)
    {
        try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
    }
}
