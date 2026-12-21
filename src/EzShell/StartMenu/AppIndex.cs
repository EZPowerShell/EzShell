using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>File = a search result from the Windows index; Command = something typed that can be run.</summary>
internal enum AppKind { Shortcut, StoreApp, Program, Setting, File, Command }

/// <summary>Something the menu can launch.</summary>
internal sealed class AppEntry
{
    public AppEntry(string name, string path, AppKind kind, string? arguments = null, string? iconPath = null)
    {
        Name = name;
        Path = path;
        Kind = kind;
        Arguments = arguments;
        IconPath = iconPath;
        SearchName = Fold(name);
        Words = SearchName.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);
        Initials = string.Concat(Words.Select(w => w[0]));
    }

    /// <summary>Lowercases and strips diacritics so "cafe" finds "Caf\u00e9".</summary>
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
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
        }
        catch (ArgumentException) { return s; } // invalid surrogates
    }

    private static readonly char[] WordSeparators = { ' ', '-', '_', '.', '(', ')', '&', ',', '+', '/' };

    public string Name { get; }
    /// <summary>.lnk/.exe/.url path, "shell:AppsFolder\AUMID", or a command/URI for settings.</summary>
    public string Path { get; }
    public AppKind Kind { get; }
    public string? Arguments { get; }
    /// <summary>Path used to load the icon when <see cref="Path"/> is not parseable by the shell.</summary>
    public string? IconPath { get; init; }
    /// <summary>Extra lowercase keywords matched by search: topics of a settings page, the exe name of a program.</summary>
    public string[] Keywords { get; init; } = Array.Empty<string>();
    /// <summary>The program a shortcut starts (null when unknown).</summary>
    public string? TargetExe { get; init; }
    /// <summary>Id under which Windows keeps this program's recent files (null when unknown).</summary>
    public string? AppId { get; set; }
    public string SearchName { get; }
    public string[] Words { get; }
    public string Initials { get; }

    public string IconSource => IconPath ?? Path;
    public bool CanPin => Kind is not (AppKind.Setting or AppKind.File or AppKind.Command);
    public bool CanRunAsAdmin => Kind is AppKind.Shortcut or AppKind.Program || (Kind == AppKind.Command && IconPath != null);
    public bool HasFileLocation => Kind is AppKind.Shortcut or AppKind.Program or AppKind.File;
}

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

    public IndexSnapshot(List<AppEntry> apps, FolderNode root, IEnumerable<string>? appsFolderPaths = null)
    {
        Apps = apps;
        Root = root;
        ByPath = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps) ByPath.TryAdd(a.Path, a);
        AppsFolderPaths = new HashSet<string>(appsFolderPaths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>False only for the placeholder used before the first indexing pass has finished.</summary>
    public bool IsLoaded { get; private init; } = true;

    /// <summary>
    /// Every "shell:AppsFolder\..." path seen while indexing, including the ones hidden from
    /// <see cref="Apps"/> because a shortcut has the same name. Empty when enumeration failed.
    /// </summary>
    public HashSet<string> AppsFolderPaths { get; }

    /// <summary>
    /// True when the index can tell whether an AppsFolder path still exists: the first pass is done
    /// and shell:AppsFolder enumeration returned something.
    /// </summary>
    public bool CanCheckAppsFolder => IsLoaded && AppsFolderPaths.Count > 0;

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
    private int _pending;                         // a pass is scheduled or running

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
        _thread = new Thread(Worker) { IsBackground = true, Name = "EzShell app index", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        _debounce = new Timer(_ => _wake.Set(), null, Timeout.Infinite, Timeout.Infinite);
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
                _watchers.Add(w);
            }
            catch (Exception ex)
            {
                Log.Warn($"Cannot watch {dir}: {ex.Message}");
            }
        }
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
            _watchers.Add(w);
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
        if (age < (long)StaleAfter.TotalMilliseconds || Volatile.Read(ref _pending) == 1) return;
        ScheduleRefresh(); // a few seconds later, so it does not compete with opening the menu
    }

    public void RefreshNow() => _wake.Set();

    public void Dispose()
    {
        _stop = true;
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
        _watchers.Clear();
        _debounce?.Dispose();
        _debounce = null;
        try { _wake.Set(); } catch { }
    }

    private void Worker()
    {
        while (!_stop)
        {
            try
            {
                Interlocked.Exchange(ref _pending, 0);
                var sw = Stopwatch.StartNew();
                var snap = Build();
                _snapshot = snap;
                Interlocked.Exchange(ref _builtTick, Environment.TickCount64);
                Log.Info($"App index: {snap.Apps.Count} entries in {sw.ElapsedMilliseconds} ms");
                Updated?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("Building the app index failed", ex);
            }
            // Sleep until a watcher, RefreshIfStale or Dispose wakes us: no periodic wake-ups.
            try { _wake.WaitOne(); } catch { return; }
        }
    }

    private static IndexSnapshot Build()
    {
        var root = new FolderNode("Programs");
        using (var links = new ShortcutReader())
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
        var byName = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps) byName.TryAdd(a.Name, a);

        var appsFolder = EnumerateAppsFolder();
        foreach (var app in appsFolder)
        {
            bool listed = byName.TryGetValue(app.Name, out var shortcut);
            // Desktop programs appear here too, under their shortcut's name and with the id Windows files their
            // recent documents under. A Store app that shares its name with a desktop program is a different one.
            if (listed && !(IsPackaged(app.AppId!) && shortcut!.TargetExe != null))
            {
                shortcut!.AppId ??= app.AppId;
                continue;
            }
            if (!listed) byName[app.Name] = app;
            apps.Add(app);
            root.Items.Add(app);
        }
        root.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new IndexSnapshot(apps, root, appsFolder.Select(a => a.Path));
    }

    /// <summary>Ids of Store (packaged) apps look like "Family_hash!App".</summary>
    private static bool IsPackaged(string appId) => appId.Contains('!');

    private static void ScanInto(FolderNode node, string dir, int depth, ShortcutReader links)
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
                string? target = links.Target(file);
                node.Items.Add(new AppEntry(name, file, AppKind.Shortcut) { TargetExe = target, Keywords = ExeKeywords(target) });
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

    private static string[] ExeKeywords(string? target) =>
        ShortcutReader.ExeKeyword(target) is { } k ? new[] { k } : Array.Empty<string>();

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
                    result.Add(new AppEntry(name, AppsFolderPrefix + path, AppKind.StoreApp) { AppId = path, Keywords = ExeKeywords(path) });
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

    /// <summary>Ranked substring / word-prefix / initials search over apps and a few settings.</summary>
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
                if (!q.Contains("uninstall") && e.SearchName.Contains("uninstall")) s -= 250;
            }
            if (s > 0) scored.Add((e, s));
        }
        return scored
            .OrderByDescending(x => x.s)
            .ThenBy(x => x.e.Name.Length)
            .ThenBy(x => x.e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.e)
            // The same program can have several shortcuts; different programs can share a name.
            .DistinctBy(e => (e.Name.ToLowerInvariant(), (e.TargetExe ?? (e.Kind == AppKind.StoreApp ? e.Path : "")).ToLowerInvariant()))
            .Take(max)
            .ToList();
    }

    private static int Score(AppEntry e, string q, string[] tokens)
    {
        string n = e.SearchName;
        if (n == q) return 1000;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 900;
        if (e.Keywords.Contains(q)) return 850;
        if (e.Words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 700;
        if (tokens.Length > 1 && tokens.All(t => e.Words.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) return 650;
        if (q.Length >= 2 && !q.Contains(' ') && e.Initials.StartsWith(q, StringComparison.Ordinal)) return 600;
        if (e.Keywords.Any(k => k.StartsWith(q, StringComparison.Ordinal))) return 550;
        if (n.Contains(q, StringComparison.Ordinal)) return 400;
        if (e.Keywords.Any(k => k.Contains(q, StringComparison.Ordinal))) return 300;
        return 0;
    }
}

/// <summary>A small catalog of Settings / Control Panel destinations for search.</summary>
internal static class SettingsCatalog
{
    private static readonly string Sys = Environment.SystemDirectory;
    private const string SettingsIcon = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    private static AppEntry S(string name, string uri, params string[] kw) =>
        new(L.T(name), uri, AppKind.Setting, iconPath: SettingsIcon) { Keywords = WithEnglish(name, kw) };

    private static AppEntry C(string name, string exe, string? args, params string[] kw) =>
        new(L.T(name), exe, AppKind.Setting, args, ResolveIcon(exe)) { Keywords = WithEnglish(name, kw) };

    /// <summary>A translated entry is still found by its English name: guides on the web use those.</summary>
    private static string[] WithEnglish(string name, string[] keywords) =>
        L.T(name) == name ? keywords : keywords.Append(AppEntry.Fold(name)).ToArray();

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
        S("Settings", "ms-settings:", "preferences", "options"),
        C("Control Panel", System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"), null, "settings"),
        S("Display settings", "ms-settings:display", "screen", "resolution", "monitor", "brightness", "scale"),
        S("Sound settings", "ms-settings:sound", "audio", "volume", "speaker", "microphone"),
        S("Bluetooth & devices", "ms-settings:bluetooth", "bluetooth", "devices", "pair"),
        S("Network & internet", "ms-settings:network", "wifi", "wi-fi", "ethernet", "internet", "vpn"),
        S("Wi-Fi settings", "ms-settings:network-wifi", "wifi", "wireless"),
        S("Personalization", "ms-settings:personalization", "theme", "colors", "dark", "light"),
        S("Background", "ms-settings:personalization-background", "wallpaper", "desktop"),
        S("Installed apps", "ms-settings:appsfeatures", "uninstall", "programs", "apps", "remove"),
        S("Default apps", "ms-settings:defaultapps", "default", "browser", "associations"),
        S("Startup apps", "ms-settings:startupapps", "startup", "autostart"),
        S("Windows Update", "ms-settings:windowsupdate", "update", "upgrade", "patch"),
        S("Date & time", "ms-settings:dateandtime", "clock", "timezone", "time zone"),
        S("Language & region", "ms-settings:regionlanguage", "language", "keyboard", "locale"),
        S("Mouse settings", "ms-settings:mousetouchpad", "mouse", "pointer", "cursor"),
        S("Touchpad settings", "ms-settings:devices-touchpad", "touchpad", "trackpad"),
        S("Printers & scanners", "ms-settings:printers", "printer", "scanner"),
        S("Power & battery", "ms-settings:powersleep", "power", "sleep", "battery", "energy"),
        S("Storage", "ms-settings:storagesense", "disk", "space", "cleanup"),
        S("Notifications", "ms-settings:notifications", "notification", "alerts", "focus"),
        S("Accounts", "ms-settings:yourinfo", "account", "user", "profile", "picture"),
        S("Sign-in options", "ms-settings:signinoptions", "password", "pin", "hello", "login"),
        S("Privacy & security", "ms-settings:privacy", "privacy", "permissions"),
        S("Windows Security", "windowsdefender:", "antivirus", "defender", "firewall", "virus"),
        S("About this PC", "ms-settings:about", "about", "system", "specs", "rename", "pc name"),
        S("Taskbar settings", "ms-settings:taskbar", "taskbar"),
        S("Multitasking", "ms-settings:multitasking", "snap", "virtual desktops", "alt tab"),
        S("Optional features", "ms-settings:optionalfeatures", "features", "optional"),
        C("Device Manager", "devmgmt.msc", null, "drivers", "hardware", "devices"),
        C("Disk Management", "diskmgmt.msc", null, "partition", "format", "volume"),
        C("Task Manager", "taskmgr.exe", null, "processes", "performance", "kill"),
        C("Environment variables", "rundll32.exe", "sysdm.cpl,EditEnvironmentVariables", "path", "env", "variables"),
        C("System properties", "SystemPropertiesAdvanced.exe", null, "advanced", "performance", "virtual memory"),
        C("Programs and Features", "appwiz.cpl", null, "uninstall", "programs", "add remove"),
        C("Network Connections", "ncpa.cpl", null, "adapter", "network adapters", "ip"),
        C("Services", "services.msc", null, "service"),
        C("Event Viewer", "eventvwr.msc", null, "logs", "events"),
        C("Registry Editor", "regedit.exe", null, "registry", "regedit"),
    };
}
