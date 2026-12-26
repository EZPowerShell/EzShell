using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>File = a search result from the Windows index; Command = typed text that can be run or opened.</summary>
internal enum AppKind { Shortcut, StoreApp, Program, Setting, File, Command }

/// <summary>Something the menu can launch.</summary>
internal sealed class AppEntry
{
    public AppEntry(string name, string path, AppKind kind, string? arguments = null, string? iconPath = null,
                    LinkTarget? link = null)
    {
        Name = name;
        Path = path;
        Kind = kind;
        Arguments = arguments;
        IconPath = iconPath;
        SearchName = Fold(name);
        Words = SearchName.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
        Initials = string.Concat(Words.Select(w => w[0]));
        Link = link;
        string? exe = kind == AppKind.Shortcut ? ProgramName(link?.Path, link?.Arguments)
            : ProgramName(path, arguments) ?? AppIndex.ShortNameOfStoreApp(path);
        IsUninstaller = SearchName.Contains("uninstall") || exe?.StartsWith("unins", StringComparison.Ordinal) == true;
        // "unins000" is no name anyone looks for, and "uni" must not list every uninstaller.
        ExeName = IsUninstaller ? null : exe;
    }

    /// <summary>
    /// Lowercases and strips diacritics so "cafe" finds "Caf\u00e9". Turkish has two letters i (dotted and
    /// dotless, each with its own capital); all four become a plain i. Marks of other scripts stay: in Japanese, for
    /// example, they make another letter.
    /// </summary>
    public static string Fold(string s)
    {
        s = s.ToLowerInvariant();
        bool ascii = true;
        foreach (char c in s) if (c > 127) { ascii = false; break; }
        if (ascii) return s;
        try
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s.Normalize(System.Text.NormalizationForm.FormD))
                if (c is < '\u0300' or > '\u036F') // the accents of Latin, Greek and Cyrillic letters
                    // Lowercase again: \u0130 (capital dotted I) has no invariant lowercase until its dot is gone.
                    sb.Append(c == '\u0131' ? 'i' : char.ToLowerInvariant(c));
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
        }
        catch (ArgumentException) { return s; } // invalid surrogates
    }

    private static readonly char[] WordSeparators = { ' ', '-', '_', '.', '(', ')', '&', ',', '+', '/' };
    private static readonly string[] ProgramExtensions = { ".exe", ".com", ".msc", ".cpl", ".bat", ".cmd" };

    /// <summary>
    /// The name people type for a program ("cmd" for ...\system32\cmd.exe), folded; null when the file is no
    /// program or says nothing about what opens: with arguments it is often a shared host (Update.exe, cmd.exe,
    /// a browser), and Windows Installer shortcuts point to an icon file under C:\Windows\Installer\{...}.
    /// </summary>
    public static string? ProgramName(string? path, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(path) || !string.IsNullOrWhiteSpace(arguments)) return null;
        if (path.Contains(@"\Installer\{", StringComparison.OrdinalIgnoreCase)) return null;
        string bare = WithoutProgramExtension(path);
        if (bare.Length == path.Length) return null;
        string name = Fold(bare.Substring(bare.LastIndexOf('\\') + 1).Trim());
        return name.Length == 0 ? null : name;
    }

    public static string WithoutProgramExtension(string file)
    {
        foreach (var ext in ProgramExtensions)
            if (file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return file.Substring(0, file.Length - ext.Length);
        return file;
    }

    /// <summary>Letters and digits only: "7-zip" and "7 zip" both become "7zip".</summary>
    public static string Compact(string folded)
    {
        foreach (char c in folded)
            if (!char.IsLetterOrDigit(c)) return string.Concat(folded.Where(char.IsLetterOrDigit));
        return folded;
    }

    public string Name { get; }
    /// <summary>.lnk/.exe/.url path, "shell:AppsFolder\AUMID", or a command/URI for settings.</summary>
    public string Path { get; }
    public AppKind Kind { get; }
    public string? Arguments { get; }
    /// <summary>Path used to load the icon when <see cref="Path"/> is not parseable by the shell.</summary>
    public string? IconPath { get; init; }
    /// <summary>Extra lowercase keywords matched by search (settings only).</summary>
    public string[] Keywords { get; init; } = Array.Empty<string>();
    /// <summary>English name of an entry that is shown translated: Windows itself may be in English (settings only).</summary>
    public string? EnglishName { get; init; }
    public string SearchName { get; }
    public string[] Words { get; }
    public string Initials { get; }
    /// <summary>What a shortcut starts (null = not a shortcut, or unreadable).</summary>
    public LinkTarget? Link { get; }
    /// <summary>Id under which Windows keeps the files last opened with this program (null = unknown).</summary>
    public string? AppId { get; set; }
    /// <summary>File name of the program without extension, folded, for search (null = none worth matching).</summary>
    public string? ExeName { get; }
    public bool IsUninstaller { get; }
    /// <summary>Start Menu folder the shortcut is in (null = top level); tells same-named programs apart.</summary>
    public string? Folder { get; init; }

    public string IconSource => IconPath ?? Path;
    public bool CanPin => Kind is AppKind.Shortcut or AppKind.StoreApp or AppKind.Program;
    /// <summary>Windows has no "Run as administrator" for web links (.url) and ClickOnce apps (.appref-ms).</summary>
    public bool CanRunAsAdmin => Kind is AppKind.Program
        || (Kind is AppKind.Shortcut && Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        // A colon further in than a drive's belongs to an address: https://example.com is no .com program.
        || (Kind is AppKind.Command && WithoutProgramExtension(Path) != Path && Path.IndexOf(':') <= 1);
    public bool HasFileLocation => Kind is AppKind.Shortcut or AppKind.Program or AppKind.File;
}

/// <summary>Program and arguments a .lnk file starts, as stored in it (nothing is looked up or resolved).</summary>
internal sealed record LinkTarget(string Path, string Arguments);

/// <summary>A merged Start Menu folder (common + per-user).</summary>
internal sealed class FolderNode
{
    public FolderNode(string name) { Name = name; }
    public string Name { get; }
    public List<string> Directories { get; } = new();
    public List<FolderNode> Folders { get; } = new();
    public List<AppEntry> Items { get; } = new();
}

/// <summary>Immutable result of one indexing pass.</summary>
internal sealed class IndexSnapshot
{
    public static readonly IndexSnapshot Empty = new(new List<AppEntry>(), new FolderNode("Programs")) { IsLoaded = false };

    public IndexSnapshot(List<AppEntry> apps, FolderNode root, IEnumerable<AppEntry>? appsFolder = null)
    {
        Apps = apps;
        Root = root;
        ByPath = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps) ByPath.TryAdd(a.Path, a);
        AppsFolderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in appsFolder ?? Array.Empty<AppEntry>()) AppsFolderNames.TryAdd(a.Path, a.Name);
    }

    /// <summary>False only for the placeholder used before the first indexing pass has finished.</summary>
    public bool IsLoaded { get; private init; } = true;

    /// <summary>
    /// Every "shell:AppsFolder\..." path seen while indexing and its name, including the ones hidden from
    /// <see cref="Apps"/> because a shortcut has the same name. Empty when enumeration failed.
    /// </summary>
    public Dictionary<string, string> AppsFolderNames { get; }

    /// <summary>
    /// True when the index can tell whether an AppsFolder path still exists: the first pass is done
    /// and shell:AppsFolder enumeration returned something.
    /// </summary>
    public bool CanCheckAppsFolder => IsLoaded && AppsFolderNames.Count > 0;

    public List<AppEntry> Apps { get; }
    public FolderNode Root { get; }
    public Dictionary<string, AppEntry> ByPath { get; }
}

/// <summary>
/// Indexes Start Menu shortcuts and shell:AppsFolder entries on a background STA thread.
/// Re-indexes on file system changes (debounced): the Start Menu folders, and the top level of the
/// per-user Packages folder (a Store app install/uninstall adds/removes a folder there). There is no
/// periodic timer: when the menu opens and the index is older than <see cref="StaleAfter"/>, it is
/// rebuilt in the background (catches anything the watchers cannot see). The thread sleeps otherwise.
/// </summary>
internal sealed class AppIndex : IDisposable
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";
    private static readonly string[] ShortcutExtensions = { ".lnk", ".url", ".appref-ms" };

    private readonly AutoResetEvent _wake = new(false);
    private readonly List<FileSystemWatcher> _watchers = new();
    private Thread? _thread;
    private Timer? _debounce;
    private volatile bool _stop;
    private volatile IndexSnapshot _snapshot = IndexSnapshot.Empty;
    private long _builtTick = long.MinValue / 2; // Environment.TickCount64 of the last finished pass
    private int _pending;                         // a pass is scheduled
    private volatile bool _building;              // a pass is running

    /// <summary>An index older than this is rebuilt the next time the menu opens.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

    /// <summary>Raised on the index thread after a new snapshot is available.</summary>
    public event Action? Updated;

    public IndexSnapshot Snapshot => _snapshot;

    public static string CommonPrograms => Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
    public static string UserPrograms => Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    public void Start()
    {
        if (_thread != null) return;
        _building = true; // from here on: the thread sets up its watchers first, which can take a while too
        _thread = new Thread(Worker) { IsBackground = true, Name = "EzShell app index", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        _debounce = new Timer(_ => _wake.Set(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Runs on the index thread: a Start Menu folder redirected to an unreachable server can take long.</summary>
    private void StartWatching()
    {
        WatchPackages();
        foreach (var dir in new[] { CommonPrograms, UserPrograms })
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                var w = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                };
                FileSystemEventHandler h = (_, _) => ScheduleRefresh();
                w.Created += h;
                w.Deleted += h;
                w.Renamed += (_, _) => ScheduleRefresh();
                w.InternalBufferSize = 64 * 1024;
                // Buffer overflow (e.g. a big installer) loses events: rescan instead of staying stale.
                w.Error += (_, e) =>
                {
                    Log.Warn($"Start Menu watcher error: {e.GetException().Message}");
                    ScheduleRefresh();
                };
                w.EnableRaisingEvents = true;
                Keep(w);
            }
            catch (Exception ex)
            {
                Log.Warn($"Cannot watch {dir}: {ex.Message}");
            }
        }
    }

    private void Keep(FileSystemWatcher w)
    {
        lock (_watchers)
        {
            if (!_stop) { _watchers.Add(w); return; }
        }
        w.Dispose(); // disposed while the watchers were being created
    }

    /// <summary>
    /// %LOCALAPPDATA%\Packages, top level only, folder names only: a Store app install or uninstall adds or
    /// removes its folder; apps writing their own data below it are not reported (no subdirectories).
    /// </summary>
    private void WatchPackages()
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(dir)) return;
            var w = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.DirectoryName,
                InternalBufferSize = 8 * 1024,
            };
            w.Created += (_, _) => ScheduleRefresh();
            w.Deleted += (_, _) => ScheduleRefresh();
            w.Error += (_, _) => ScheduleRefresh();
            w.EnableRaisingEvents = true;
            Keep(w);
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot watch the Packages folder: {ex.Message}");
        }
    }

    public void ScheduleRefresh()
    {
        Interlocked.Exchange(ref _pending, 1);
        try { _debounce?.Change(3000, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    /// <summary>Called when the menu opens: re-index in the background if the index is old.</summary>
    public void RefreshIfStale()
    {
        if (_thread == null || _stop) return;
        long age = Environment.TickCount64 - Interlocked.Read(ref _builtTick);
        // Also not during a pass, the first one after sign-in above all: its result is as new as it gets.
        if (!NeedsRefresh(age, Volatile.Read(ref _pending) == 1, _building)) return;
        ScheduleRefresh(); // a few seconds later, so it does not compete with opening the menu
    }

    /// <summary>Whether opening the menu should start another pass over an index of this age (milliseconds).</summary>
    internal static bool NeedsRefresh(long ageMs, bool scheduled, bool building) =>
        ageMs >= (long)StaleAfter.TotalMilliseconds && !scheduled && !building;

    public void RefreshNow() => _wake.Set();

    public void Dispose()
    {
        _stop = true;
        lock (_watchers)
        {
            foreach (var w in _watchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            _watchers.Clear();
        }
        _debounce?.Dispose();
        _debounce = null;
        try { _wake.Set(); } catch { }
    }

    private void Worker()
    {
        StartWatching();
        while (!_stop)
        {
            try
            {
                Interlocked.Exchange(ref _pending, 0);
                _building = true;
                var sw = Stopwatch.StartNew();
                var snap = Build();
                _snapshot = snap;
                Interlocked.Exchange(ref _builtTick, Environment.TickCount64);
                _building = false;
                Log.Info($"App index: {snap.Apps.Count} entries in {sw.ElapsedMilliseconds} ms");
                Updated?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("Building the app index failed", ex);
            }
            finally { _building = false; }
            // Sleep until a watcher, RefreshIfStale or Dispose wakes us: no periodic wake-ups.
            try { _wake.WaitOne(); } catch { return; }
        }
    }

    private static IndexSnapshot Build()
    {
        var root = new FolderNode("Programs");
        using (var links = new LinkReader())
        {
            foreach (var dir in new[] { CommonPrograms, UserPrograms })
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    ScanInto(root, dir, 0, links);
            }
        }
        SortTree(root);

        var apps = new List<AppEntry>();
        CollectApps(root, apps);

        var appsFolder = EnumerateAppsFolder();
        var added = AddMissingFrom(appsFolder, apps, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        root.Items.AddRange(added);
        root.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new IndexSnapshot(apps, root, appsFolder);
    }

    /// <summary>
    /// Adds the AppsFolder entries that <paramref name="apps"/> does not have yet and returns them. Windows lists
    /// every shortcut there again under the same name, so a same-named entry is normally the same program.
    /// </summary>
    public static List<AppEntry> AddMissingFrom(IEnumerable<AppEntry> appsFolder, List<AppEntry> apps, string windowsDir)
    {
        appsFolder = appsFolder.ToList();
        var byName = apps.ToLookup(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var sameName = appsFolder.ToLookup(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = new List<AppEntry>();
        foreach (var app in appsFolder)
        {
            bool newName = taken.Add(app.Name) && !byName.Contains(app.Name);
            if (newName || (IsStorePackage(app.Path) && byName[app.Name].All(e => IsOtherProgram(e.Link, windowsDir))))
                added.Add(app);
            // With several of one name ("Uninstall") nothing says which shortcut has which id.
            else if (byName[app.Name].Count() == 1 && sameName[app.Name].Count() == 1)
                byName[app.Name].First().AppId = app.AppId;
        }
        apps.AddRange(added);
        return added;
    }

    /// <summary>True for "shell:AppsFolder\Name_publisherhash!App": a Store (packaged) app, not a desktop shortcut.</summary>
    public static bool IsStorePackage(string path)
    {
        int bang = path.IndexOf('!');
        int mark = bang < 0 ? -1 : path.LastIndexOf('_', bang);
        return mark > 0 && bang - mark == 14; // the publisher hash is always 13 characters
    }

    /// <summary>
    /// Whether a shortcut certainly starts something else than the same-named Store app: a program of its own.
    /// Windows' own shortcuts (Settings, the old Notepad) and unreadable ones may well open the Store app.
    /// </summary>
    private static bool IsOtherProgram(LinkTarget? link, string windowsDir)
    {
        if (link == null || !link.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (link.Arguments.Length > 0) return false; // may be a website app, which browsers list as a Store app too
        return !link.Path.StartsWith("%", StringComparison.Ordinal)
            && !(windowsDir.Length > 0 && link.Path.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase))
            && !link.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What people type for a few of Windows' own Store apps. Only shortcuts tell the program behind them, and
    /// these had none left when they moved to the Store.
    /// </summary>
    private static readonly Dictionary<string, string> StoreAppShortNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Paint_8wekyb3d8bbwe"] = "mspaint",
        ["Microsoft.WindowsTerminal_8wekyb3d8bbwe"] = "wt",
        ["Microsoft.WindowsCalculator_8wekyb3d8bbwe"] = "calc",
        ["Microsoft.ScreenSketch_8wekyb3d8bbwe"] = "snippingtool",
    };

    public static string? ShortNameOfStoreApp(string path)
    {
        if (!path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        string id = path.Substring(AppsFolderPrefix.Length).Split('!')[0];
        return StoreAppShortNames.GetValueOrDefault(id);
    }

    /// <summary>
    /// A readable name for an AppsFolder id while the index has none (just signed in, or the app is gone):
    /// "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" gives "WindowsTerminal", "{...}\7-Zip\7zFM.exe" gives "7zFM".
    /// </summary>
    public static string NameFromAppId(string path)
    {
        string id = path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(AppsFolderPrefix.Length) : path;
        int slash = id.LastIndexOf('\\');
        if (slash >= 0) return AppEntry.WithoutProgramExtension(id.Substring(slash + 1));
        if (IsStorePackage(path)) id = id.Substring(0, id.LastIndexOf('_', id.IndexOf('!')));
        else id = id.Split('!')[0];
        // The most specific part is the last one that is a name: Microsoft.Office.WINWORD.EXE.15 is WINWORD.
        foreach (var part in id.Split('.').Reverse())
            if (part.Any(char.IsLetter) && !part.StartsWith('{') && !part.Equals("EXE", StringComparison.OrdinalIgnoreCase)
                && !part.Equals("AutoGenerated", StringComparison.OrdinalIgnoreCase) && !part.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                return part;
        return "Program";
    }

    private static void ScanInto(FolderNode node, string dir, int depth, LinkReader links)
    {
        if (depth > 8) return;
        node.Directories.Add(dir);
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(file);
                if (!ShortcutExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                string name = DisplayName(file, stripExtension: true);
                if (node.Items.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                node.Items.Add(new AppEntry(name, file, AppKind.Shortcut, link: links.Read(file))
                {
                    Folder = depth > 0 ? node.Name : null,
                });
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    var attr = File.GetAttributes(sub);
                    if ((attr & FileAttributes.Hidden) != 0) continue;
                }
                catch { continue; }
                // Merge the common and per-user copies by their on-disk name (the localized names can
                // differ if only one of them has a desktop.ini), but show the localized name.
                string rawName = Path.GetFileName(sub);
                string name = DisplayName(sub, stripExtension: false);
                var child = node.Folders.FirstOrDefault(f =>
                    string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)
                    || f.Directories.Any(d => string.Equals(Path.GetFileName(d), rawName, StringComparison.OrdinalIgnoreCase)));
                if (child == null)
                {
                    child = new FolderNode(name);
                    node.Folders.Add(child);
                }
                ScanInto(child, sub, depth + 1, links);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Skip unreadable folders.
        }
    }

    /// <summary>
    /// Localized shell display name of a Start Menu file or folder (desktop.ini LocalizedResourceName /
    /// [LocalizedFileNames]), falling back to the file name.
    /// </summary>
    private static string DisplayName(string path, bool stripExtension)
    {
        string fallback = stripExtension ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        string? name = Native.GetShellDisplayName(path);
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        if (stripExtension)
        {
            // With "show file extensions" on, some types (e.g. .appref-ms) keep their extension.
            string ext = Path.GetExtension(path);
            if (ext.Length > 0 && name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - ext.Length);
        }
        return name.Trim().Length == 0 ? fallback : name.Trim();
    }

    private static void SortTree(FolderNode node)
    {
        node.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        node.Folders.RemoveAll(f => IsEmpty(f));
        node.Folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        foreach (var f in node.Folders) SortTree(f);
    }

    private static bool IsEmpty(FolderNode f) => f.Items.Count == 0 && f.Folders.All(IsEmpty);

    private static void CollectApps(FolderNode node, List<AppEntry> into)
    {
        into.AddRange(node.Items);
        foreach (var f in node.Folders) CollectApps(f, into);
    }

    /// <summary>
    /// Lists shell:AppsFolder (Store apps and registered desktop apps). Must run on an STA thread.
    /// Late-bound IDispatch calls go through Type.InvokeMember rather than C# <c>dynamic</c>: dynamic pulls in
    /// Microsoft.CSharp, System.Linq.Expressions and the DLR binder caches, and compiles a call site per
    /// member, several MB of code and loader heap that stay for the life of the process.
    /// </summary>
    private static List<AppEntry> EnumerateAppsFolder()
    {
        var result = new List<AppEntry>();
        object? shell = null;
        object? folder = null;
        object? items = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return result;
            shell = Activator.CreateInstance(type);
            if (shell == null) return result;
            folder = ComCall(shell, "NameSpace", "shell:::{4234d49b-0245-4df3-b780-3893943456e1}")
                     ?? ComCall(shell, "NameSpace", "shell:AppsFolder");
            if (folder == null) return result;
            items = ComCall(folder, "Items");
            if (items == null) return result;
            int count = Convert.ToInt32(ComGet(items, "Count"));
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = ComCall(items, "Item", i);
                    if (item == null) continue;
                    string? name = ComGet(item, "Name") as string;
                    string? path = ComGet(item, "Path") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                    if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new AppEntry(name, AppsFolderPrefix + path, AppKind.StoreApp) { AppId = path });
                }
                catch
                {
                    // Skip odd items.
                }
                finally
                {
                    ReleaseCom(item);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Enumerating shell:AppsFolder failed: {(ex as System.Reflection.TargetInvocationException)?.InnerException?.Message ?? ex.Message}");
        }
        finally
        {
            ReleaseCom(items);
            ReleaseCom(folder);
            ReleaseCom(shell);
            // Unload in-process shell extensions the enumeration loaded and no longer uses.
            try { CoFreeUnusedLibrariesEx(0, 0); } catch { }
        }
        return result;
    }

    private static object? ComCall(object target, string method, params object?[] args) =>
        target.GetType().InvokeMember(method, System.Reflection.BindingFlags.InvokeMethod, null, target, args);

    private static object? ComGet(object target, string property) =>
        target.GetType().InvokeMember(property, System.Reflection.BindingFlags.GetProperty, null, target, null);

    [DllImport("ole32.dll")]
    private static extern void CoFreeUnusedLibrariesEx(uint unloadDelayMs, uint reserved);

    private static void ReleaseCom(object? o)
    {
        try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
    }

    // ------------------------------------------------------------------------------------------
    // Search

    /// <summary>
    /// Ranked search over apps or a few settings pages: the whole name or its beginning, then the program's whole
    /// file name ("cmd", "wt": whoever types that means that program), then other matches in the shown name (word
    /// prefix, initials, anywhere), names that match without their spaces and punctuation ("7zip", "vscode"), and
    /// the beginning of the file name.
    /// </summary>
    public static List<AppEntry> Search(IndexSnapshot snap, string query, RecentPrograms recents, int max, bool settings)
    {
        string q = AppEntry.Fold(query.Trim());
        if (q.Length == 0) return new List<AppEntry>();
        string[] tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<AppEntry> source = settings ? SettingsCatalog.Entries : snap.Apps;

        var scored = new List<(AppEntry e, int s)>();
        foreach (var e in source)
        {
            int s = Score(e, q, tokens);
            if (s <= 0) continue;
            if (!settings)
            {
                s += Math.Min(recents.CountFor(e.Path) * 10, 100);
                if (e.IsUninstaller && !q.Contains("uninstall")) s -= 250;
            }
            if (s > 0) scored.Add((e, s));
        }
        return scored
            .OrderByDescending(x => x.s)
            .ThenBy(x => x.e.Name.Length)
            .ThenBy(x => x.e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.e)
            // One program often has several shortcuts of the same name; different programs can share a name too
            // ("Uninstall"), and those must all be found.
            .DistinctBy(e => (e.Name.ToLowerInvariant(), (e.Link?.ToString() ?? e.Path).ToLowerInvariant()))
            .Take(max)
            .ToList();
    }

    /// <summary>Whether a settings result repeats a program in the list (Control Panel, Task Manager, Services...).</summary>
    public static bool IsListedAsProgram(AppEntry setting, IEnumerable<AppEntry> programs)
    {
        // A page of the Settings app is never a program, even when some program is called "Storage" too.
        const string page = "ms-settings:";
        if (setting.Path.StartsWith(page, StringComparison.Ordinal) && setting.Path.Length > page.Length) return false;
        return programs.Any(p => string.Equals(p.Name, setting.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name, setting.EnglishName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The text to show for each program in a list: same-named ones get their Start Menu folder added.</summary>
    public static List<string> Labels(IReadOnlyList<AppEntry> results)
    {
        var names = results.ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        return results.Select(e =>
            names[e.Name].Count() < 2 ? e.Name
            : e.Folder != null ? $"{e.Name} ({e.Folder})"
            : IsStorePackage(e.Path) ? L.F("{0} (Store app)", e.Name) : e.Name).ToList();
    }

    public static int Score(AppEntry e, string q, string[] tokens)
    {
        string n = e.SearchName;
        if (n == q) return 1000;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 900;
        if (e.ExeName != null && e.ExeName == AppEntry.WithoutProgramExtension(q)) return 750;
        if (e.Words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 700;
        if (tokens.Length > 1 && tokens.All(t => e.Words.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) return 650;
        if (q.Length >= 2 && !q.Contains(' ') && e.Initials.StartsWith(q, StringComparison.Ordinal)) return 600;
        if (e.Keywords.Any(k => k.StartsWith(q, StringComparison.Ordinal))) return 550;
        if (n.Contains(q, StringComparison.Ordinal)) return 400;
        string compact = AppEntry.Compact(q);
        if (MatchesAcrossWords(e.Words, compact)) return 380;
        // From three letters on: one or two would add every program whose file starts with them.
        if (e.ExeName != null && compact.Length >= 3
            && AppEntry.Compact(e.ExeName).StartsWith(compact, StringComparison.Ordinal)) return 320;
        if (e.Keywords.Any(k => k.Contains(q, StringComparison.Ordinal))) return 300;
        return 0;
    }

    /// <summary>
    /// True when <paramref name="q"/> (letters and digits only) is made of the beginnings of consecutive words:
    /// "7zip" for "7-Zip File Manager", "vscode" for "Visual Studio Code", "libreoff" for "Libre Office".
    /// </summary>
    public static bool MatchesAcrossWords(string[] words, string q)
    {
        if (q.Length is < 3 or > 63) return false;
        ulong reached = 1; // bit i: the words so far can end after i letters of q; 0 = start at the next word
        foreach (var word in words)
        {
            string w = AppEntry.Compact(word);
            if (w.Length == 0) continue;
            ulong next = 1;
            for (int from = 0; from < q.Length; from++)
            {
                if ((reached >> from & 1) == 0) continue;
                for (int n = 0; n < w.Length && from + n < q.Length && w[n] == q[from + n]; n++)
                    next |= 1UL << (from + n + 1);
            }
            if ((next >> q.Length & 1) != 0) return true;
            reached = next;
        }
        return false;
    }
}

/// <summary>
/// Reads what .lnk files start. Only the file itself is read: the target is not resolved or checked, so shortcuts
/// to unreachable servers cost nothing. One shell object is reused for all files; use from one STA thread.
/// </summary>
internal sealed class LinkReader : IDisposable
{
    private const uint SLGP_RAWPATH = 4;
    private IShellLinkW? _link;

    public LinkReader()
    {
        try { _link = (IShellLinkW)new ShellLinkObject(); }
        catch (Exception ex) { Log.Warn($"Shortcut targets cannot be read: {ex.Message}"); }
    }

    public LinkTarget? Read(string file)
    {
        if (_link == null || !file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)_link).Load(file, 0 /* STGM_READ */);
            var path = new System.Text.StringBuilder(1024);
            if (_link.GetPath(path, path.Capacity, IntPtr.Zero, SLGP_RAWPATH) != 0 || path.Length == 0) return null;
            var args = new System.Text.StringBuilder(1024);
            if (_link.GetArguments(args, args.Capacity) != 0) args.Clear();
            return new LinkTarget(path.ToString(), args.ToString().Trim());
        }
        catch { return null; } // damaged shortcut: still listed, just not found by its program's name
    }

    public void Dispose()
    {
        try { if (_link != null) Marshal.FinalReleaseComObject(_link); } catch { }
        _link = null;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkObject { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        // The rest of the interface is not used.
    }
}

/// <summary>A small catalog of Settings / Control Panel destinations for search.</summary>
internal static class SettingsCatalog
{
    private static readonly string Sys = Environment.SystemDirectory;
    private const string SettingsIcon = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    private static AppEntry S(string name, string uri, string keywords) =>
        new(L.T(name), uri, AppKind.Setting, iconPath: SettingsIcon) { EnglishName = name, Keywords = Words(name, keywords) };

    private static AppEntry C(string name, string exe, string? args, string keywords) =>
        new(L.T(name), exe, AppKind.Setting, args, ResolveIcon(exe)) { EnglishName = name, Keywords = Words(name, keywords) };

    /// <summary>
    /// What else finds an entry: the keywords, comma-separated in one text so that a translation can have as many as it
    /// needs. In another language the English ones and the English name count too: guides on the web use those.
    /// </summary>
    private static string[] Words(string name, string keywords)
    {
        string translated = L.T(keywords);
        if (translated != keywords) translated += "," + keywords;
        if (L.T(name) != name) translated += "," + name;
        return translated.Split(',', StringSplitOptions.TrimEntries).Select(AppEntry.Fold).Distinct().ToArray();
    }

    /// <summary>regedit.exe lives in %windir%, not System32; fall back to it so the icon is found.</summary>
    private static string ResolveIcon(string exe)
    {
        string inSys = Path.Combine(Sys, exe.EndsWith(".msc", StringComparison.OrdinalIgnoreCase) ? "mmc.exe" : exe);
        if (File.Exists(inSys) || exe.EndsWith(".cpl", StringComparison.OrdinalIgnoreCase)) return inSys;
        string inWin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), exe);
        return File.Exists(inWin) ? inWin : inSys;
    }

    public static readonly List<AppEntry> Entries = new()
    {
        S("Settings", "ms-settings:", "preferences, options"),
        C("Control Panel", System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"), null, "settings"),
        S("Display settings", "ms-settings:display", "screen, resolution, monitor, brightness, scale"),
        S("Sound settings", "ms-settings:sound", "audio, volume, speaker, microphone"),
        S("Bluetooth & devices", "ms-settings:bluetooth", "bluetooth, devices, pair"),
        S("Network & internet", "ms-settings:network", "wifi, wi-fi, ethernet, internet, vpn"),
        S("Wi-Fi settings", "ms-settings:network-wifi", "wifi, wireless"),
        S("Personalization", "ms-settings:personalization", "theme, colors, dark, light"),
        S("Background", "ms-settings:personalization-background", "wallpaper, desktop"),
        S("Installed apps", "ms-settings:appsfeatures", "uninstall, programs, apps, remove"),
        S("Default apps", "ms-settings:defaultapps", "default, browser, associations"),
        S("Startup apps", "ms-settings:startupapps", "startup, autostart"),
        S("Windows Update", "ms-settings:windowsupdate", "update, upgrade, patch"),
        S("Date & time", "ms-settings:dateandtime", "clock, timezone, time zone"),
        S("Language & region", "ms-settings:regionlanguage", "language, keyboard, locale"),
        S("Mouse settings", "ms-settings:mousetouchpad", "mouse, pointer, cursor"),
        S("Touchpad settings", "ms-settings:devices-touchpad", "touchpad, trackpad"),
        S("Printers & scanners", "ms-settings:printers", "printer, scanner"),
        S("Power & battery", "ms-settings:powersleep", "power, sleep, battery, energy"),
        S("Storage", "ms-settings:storagesense", "disk, space, cleanup"),
        S("Notifications", "ms-settings:notifications", "notification, alerts, focus"),
        S("Accounts", "ms-settings:yourinfo", "account, user, profile, picture"),
        S("Sign-in options", "ms-settings:signinoptions", "password, pin, hello, login"),
        S("Privacy & security", "ms-settings:privacy", "privacy, permissions"),
        S("Windows Security", "windowsdefender:", "antivirus, defender, firewall, virus"),
        S("About this PC", "ms-settings:about", "about, system, specs, rename, pc name"),
        S("Taskbar settings", "ms-settings:taskbar", "taskbar"),
        S("Multitasking", "ms-settings:multitasking", "snap, virtual desktops, alt tab"),
        S("Optional features", "ms-settings:optionalfeatures", "features, optional"),
        C("Device Manager", "devmgmt.msc", null, "drivers, hardware, devices"),
        C("Disk Management", "diskmgmt.msc", null, "partition, format, volume"),
        C("Task Manager", "taskmgr.exe", null, "processes, performance, kill"),
        C("Environment variables", "rundll32.exe", "sysdm.cpl,EditEnvironmentVariables", "path, env, variables"),
        C("System properties", "SystemPropertiesAdvanced.exe", null, "advanced, performance, virtual memory"),
        C("Programs and Features", "appwiz.cpl", null, "uninstall, programs, add remove"),
        C("Network Connections", "ncpa.cpl", null, "adapter, network adapters, ip"),
        C("Services", "services.msc", null, "service"),
        C("Event Viewer", "eventvwr.msc", null, "logs, events"),
        C("Registry Editor", "regedit.exe", null, "registry, regedit"),
    };
}
