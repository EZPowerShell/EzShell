using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Finds files and folders in the Windows Search index: by name first, then by what is in them. Queries run on the
/// thread pool, one text at a time; only the newest text matters. ADODB ships with Windows and is called late-bound
/// (as AppIndex does with the shell), so no package is needed.
/// </summary>
internal sealed class FileSearch
{
    public const int MaxResults = 6;
    private const string Connection = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';";
    internal const string NameColumn = "System.FileName", ContentsColumn = "System.Search.Contents";
    /// <summary>More rows than needed are asked for, because shortcuts and app data are dropped afterwards.</summary>
    private const int Fetch = 24;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(180);
    // Names soon again: Windows starts its search service some minutes after sign-in.
    private const long RetryNamesMs = 60_000, RetryContentsMs = 5 * 60_000;
    /// <summary>Longer than the two timeouts of a query together. One that hangs anyway must not end file search for good.</summary>
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(15);

    private readonly DispatcherTimer _pause;
    private readonly Action<string, List<AppEntry>> _found;
    private string _wanted = "";
    private bool _running;
    // Names and contents fail separately: a contents query can time out on a large index that finds names at once.
    private long _namesFailed = -RetryNamesMs, _contentsFailed = -RetryContentsMs;

    /// <param name="found">
    /// Called on the UI thread with the searched text and all files found so far; the last time with
    /// <see cref="IsSearching"/> off, also when nothing was found.
    /// </param>
    public FileSearch(Action<string, List<AppEntry>> found)
    {
        _found = found;
        _pause = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher) { Interval = TypingPause };
        _pause.Tick += (_, _) => { _pause.Stop(); RunNext(); };
    }

    /// <summary>More results for the newest text may still come.</summary>
    public bool IsSearching { get; private set; }

    /// <summary>Searches for <paramref name="text"/> once typing pauses; an empty text cancels.</summary>
    public void Request(string text)
    {
        _wanted = text;
        _pause.Stop();
        IsSearching = text.Trim().Length >= 2 && Words(text).Count > 0 && !FailedLately(_namesFailed, RetryNamesMs);
        if (IsSearching) _pause.Start();
    }

    private static bool FailedLately(long tick, long wait) => Environment.TickCount64 - tick < wait;

    private async void RunNext()
    {
        if (_running) return; // it goes on with the newest text when it is done
        _running = true;
        string text = _wanted;
        var files = new List<AppEntry>();
        try
        {
            files = await Task.Run(() => Query(text, NameColumn, files)).WaitAsync(GiveUp);
            if (files.Count < MaxResults && text == _wanted && !FailedLately(_contentsFailed, RetryContentsMs))
            {
                if (files.Count > 0) _found(text, files);
                try { files = await Task.Run(() => Query(text, ContentsColumn, files)).WaitAsync(GiveUp); }
                catch (Exception ex)
                {
                    _contentsFailed = Environment.TickCount64;
                    Log.Warn($"Searching in files failed; searching only file names for a while: {Reason(ex)}");
                }
            }
        }
        catch (Exception ex)
        {
            // Usually: the Windows Search service is switched off. Don't try again on every key press.
            _namesFailed = Environment.TickCount64;
            Log.Warn($"File search is not available: {Reason(ex)}");
        }
        finally { _running = false; }

        if (text == _wanted)
        {
            IsSearching = false;
            _found(text, files);
        }
        else if (IsSearching && !_pause.IsEnabled) RunNext();
    }

    private static string Reason(Exception ex) => (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;

    /// <summary>The files in <paramref name="found"/> and then those the query adds.</summary>
    private static List<AppEntry> Query(string text, string column, List<AppEntry> found)
    {
        var results = new List<AppEntry>(found);
        if (BuildQuery(text, column) is not { } sql) return results;
        var type = Type.GetTypeFromProgID("ADODB.Connection") ?? throw new InvalidOperationException("ADODB is missing");
        object connection = Activator.CreateInstance(type)!;
        try
        {
            Set(connection, "ConnectionTimeout", 5);
            Set(connection, "CommandTimeout", 5);
            Call(connection, "Open", Connection);
            var seen = results.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, url) in Execute(connection, sql))
            {
                if (results.Count >= MaxResults) break;
                if (PathFromUrl(url) is { } path && IsWanted(path) && seen.Add(path))
                    results.Add(new AppEntry(name, path, AppKind.File));
            }
            return results;
        }
        finally
        {
            try { Call(connection, "Close"); } catch { }
            Release(connection);
        }
    }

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
            if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                word.Append(c);
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        return words;
    }

    /// <summary>The files that still match while more letters are typed, so they don't blink until the new results arrive.</summary>
    internal static List<AppEntry> StillMatching(List<AppEntry> files, string text)
    {
        var words = Words(AppEntry.Fold(text));
        return files.Where(e => words.All(w => e.SearchName.Contains(w, StringComparison.Ordinal))).ToList();
    }

    /// <summary>
    /// The newest files are none, and the list shows no program or setting either. <paramref name="shown"/> counts
    /// the programs and settings on screen plus one for the message, which is empty while there are results.
    /// </summary>
    internal static bool LeavesNothing(int files, int shown) => files == 0 && shown <= 1;

    /// <summary>"file:C:/Users/me/a.txt" gives "C:\Users\me\a.txt"; null for anything that is not a file.</summary>
    internal static string? PathFromUrl(string url)
    {
        const string prefix = "file:";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string path = url[prefix.Length..].Replace('/', '\\');
        if (path.StartsWith(@"\\\", StringComparison.Ordinal)) path = path[3..]; // "file:///C:/..."
        return CommandResolver.IsPath(path) ? path : null;
    }

    /// <summary>Start menu shortcuts are in the program results already, and app data is of no use to anyone.</summary>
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
