using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>Creates themed context menus and lazily populated cascading folder menus.</summary>
internal sealed class MenuFactory
{
    private const int MaxFolderEntries = 250;
    private static ResourceDictionary? _styles;
    private static bool _stylesTried;

    private readonly List<ContextMenu> _open = new();
    private readonly MenuTheme _theme;
    private readonly IconLoader _icons;
    private readonly Action<string> _openPath;

    public MenuFactory(MenuTheme theme, IconLoader icons, Action<string> openPath)
    {
        _theme = theme;
        _icons = icons;
        _openPath = openPath;
    }

    /// <summary>
    /// When set, right-clicking a folder in a cascading menu offers "Add folder to Start menu", which
    /// calls this with the folder path.
    /// </summary>
    public Action<string>? AddFolderToStartMenu { get; set; }

    /// <summary>Shared styles from MenuStyles.xaml (null if they failed to load).</summary>
    public static ResourceDictionary? Styles
    {
        get
        {
            if (_stylesTried) return _styles;
            _stylesTried = true;
            try
            {
                _styles = Application.LoadComponent(new Uri("/EzShell;component/StartMenu/MenuStyles.xaml", UriKind.Relative)) as ResourceDictionary;
            }
            catch (Exception ex)
            {
                Log.Error("Loading Start menu styles failed; using default styles", ex);
                _styles = null;
            }
            return _styles;
        }
    }

    /// <summary>Puts the theme brushes used by MenuStyles.xaml into a resource dictionary.</summary>
    public void ApplyBrushes(ResourceDictionary res)
    {
        res["SR.MenuBg"] = _theme.MenuBackground;
        res["SR.MenuFg"] = _theme.MenuForeground;
        res["SR.MenuBorder"] = _theme.MenuBorder;
        res["SR.MenuHover"] = _theme.Hover;
        res["SR.MenuHoverLine"] = _theme.HoverOutline;
        res["SR.MenuHoverFg"] = _theme.HoverForeground ?? _theme.MenuForeground;
        // Contrast themes have a colour for this; fading a colour the user chose to be readable would undo it.
        res["SR.MenuDisabledFg"] = _theme.HighContrast ? _theme.DisabledForeground : _theme.MenuForeground;
        res["SR.MenuDisabledOpacity"] = _theme.HighContrast ? 1.0 : 0.45;
        res["SR.ScrollThumb"] = _theme.ScrollThumb;
    }

    public ContextMenu Create()
    {
        var menu = new ContextMenu();
        var styles = Styles;
        if (styles != null)
        {
            menu.Resources.MergedDictionaries.Add(styles);
            if (styles["SR.ContextMenu"] is Style st) menu.Style = st;
        }
        ApplyBrushes(menu.Resources);
        menu.MaxHeight = 640;
        menu.Opened += (_, _) => { if (!_open.Contains(menu)) _open.Add(menu); };
        menu.Closed += (_, _) => _open.Remove(menu);
        return menu;
    }

    /// <summary>Closes every menu created by this factory that is still open.</summary>
    public void CloseAll()
    {
        foreach (var m in _open.ToList())
        {
            try { m.IsOpen = false; } catch { }
        }
        _open.Clear();
    }

    public MenuItem Item(string header, Action? click, string? iconPath = null, bool bold = false, bool enabled = true)
    {
        var mi = new MenuItem
        {
            Header = new TextBlock { Text = header, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 },
            IsEnabled = enabled,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        if (iconPath != null)
        {
            var img = new Image { Width = 16, Height = 16 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            _icons.Request(img, iconPath, 16);
            mi.Icon = img;
        }
        if (click != null)
        {
            mi.Click += (_, e) =>
            {
                if (e.OriginalSource != mi) return;
                e.Handled = true;
                try { click(); }
                catch (Exception ex) { Log.Error($"Menu action '{header}' failed", ex); }
            };
        }
        return mi;
    }

    /// <summary>Fills <paramref name="parent"/> with "Open" plus the folder's subfolders and files.</summary>
    public void FillFolder(ItemsControl parent, string dir)
    {
        parent.Items.Clear();
        parent.Items.Add(Item(L.T("Open"), () => _openPath(dir), bold: true));
        parent.Items.Add(new Separator());
        Fill(parent, () => FolderListing.Read(dir), PathCheck.MayBlock(dir), listing =>
        {
            int count = 0;
            foreach (var d in listing.Folders)
            {
                if (++count > MaxFolderEntries) break;
                parent.Items.Add(FolderItem(Path.GetFileName(d), d));
            }
            foreach (var f in listing.Files)
            {
                if (++count > MaxFolderEntries) break;
                string name = IsShortcut(f) ? Path.GetFileNameWithoutExtension(f) : Path.GetFileName(f);
                string path = f;
                parent.Items.Add(Item(name, () => _openPath(path), iconPath: f));
            }
            if (count > MaxFolderEntries)
                parent.Items.Add(Item(L.T("More..."), () => _openPath(dir)));
            if (count == 0)
                parent.Items.Add(Item(listing.Problem ?? L.T("(Empty)"), null, enabled: false));
        });
    }

    /// <summary>How long the UI thread waits for a local folder before showing "Loading...".</summary>
    private const int LocalWaitMs = 80;

    /// <summary>
    /// Reads on another thread and adds the result when it is there, with "Loading..." until then. Local folders are
    /// ready within milliseconds and get a short wait instead, so their menus open complete and don't jump.
    /// </summary>
    private void Fill<T>(ItemsControl parent, Func<T> read, bool mayBlock, Action<T> add)
    {
        // Own thread rather than the pool: a dead server can hold on to it for a minute.
        var task = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (!mayBlock && task.Wait(LocalWaitMs))
        {
            add(task.Result);
            return;
        }
        var loading = Item(L.T("Loading..."), null, enabled: false);
        parent.Items.Add(loading);
        task.ContinueWith(t => parent.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (parent is ContextMenu { IsOpen: false }) return; // closed meanwhile; the next open starts afresh
            parent.Items.Remove(loading);
            if (t.IsCompletedSuccessfully) add(t.Result);
        })), TaskScheduler.Default);
    }

    /// <summary>A submenu for a folder that lists its contents when first opened.</summary>
    public MenuItem FolderItem(string name, string dir)
    {
        var mi = Item(name, null, iconPath: dir);
        mi.Items.Add(Item("...", null, enabled: false));
        bool loaded = false;
        mi.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != mi || loaded) return;
            loaded = true;
            try { FillFolder(mi, dir); }
            catch (Exception ex) { Log.Error($"Listing {dir} failed", ex); }
        };
        if (AddFolderToStartMenu != null)
        {
            // A MenuItem treats a right click as a click (and handles it), so ContextMenuService never
            // opens a ContextMenu on it: open our own from the tunnelling event before that happens.
            // Events from the items of this folder's own submenu tunnel through here too: only react
            // when this item is the closest MenuItem to the click.
            mi.PreviewMouseRightButtonUp += (_, e) =>
            {
                try
                {
                    if (e.Handled || ClosestMenuItem(e.OriginalSource as DependencyObject) != mi) return;
                    e.Handled = true;
                    ShowFolderItemMenu(mi, dir);
                }
                catch (Exception ex) { Log.Error($"Opening the menu of {dir} failed", ex); }
            };
            // Keep the right button down from opening / toggling the submenu under the context menu.
            mi.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (ClosestMenuItem(e.OriginalSource as DependencyObject) == mi) e.Handled = true;
            };
        }
        return mi;
    }

    private void ShowFolderItemMenu(MenuItem owner, string dir)
    {
        var add = AddFolderToStartMenu;
        if (add == null) return;
        var menu = Create();
        menu.Items.Add(Item(L.T("Open"), () => _openPath(dir), bold: true));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("Add folder to Start menu"), () => add(dir)));
        menu.PlacementTarget = owner;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static MenuItem? ClosestMenuItem(DependencyObject? d)
    {
        while (d != null && d is not MenuItem)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as MenuItem;
    }

    /// <summary>Drives for the "This PC" menu (no volume labels: those can block on slow drives).</summary>
    public void FillDrives(ItemsControl parent)
    {
        parent.Items.Clear();
        parent.Items.Add(Item(L.T("Open"), () => Launcher.Explorer("shell:MyComputerFolder"), bold: true));
        parent.Items.Add(new Separator());
        Fill(parent, ReadDrives, mayBlock: false, drives =>
        {
            foreach (var (name, type) in drives)
            {
                string letter = name.TrimEnd('\\');
                string kind = type switch
                {
                    DriveType.Fixed => L.T("Local Disk"),
                    DriveType.Removable => L.T("Removable Disk"),
                    DriveType.Network => L.T("Network Drive"),
                    DriveType.CDRom => L.T("DVD Drive"),
                    _ => L.T("Drive"),
                };
                parent.Items.Add(FolderItem($"{kind} ({letter})", name));
            }
        });
    }

    private static List<(string name, DriveType type)> ReadDrives()
    {
        try { return DriveInfo.GetDrives().Select(d => (d.Name, d.DriveType)).ToList(); }
        catch (Exception ex)
        {
            Log.Warn($"Listing drives failed: {ex.Message}");
            return new();
        }
    }

    private static bool IsShortcut(string f) =>
        f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The visible contents of a folder, sorted by name; <see cref="Problem"/> says why there are none.</summary>
internal sealed record FolderListing(List<string> Folders, List<string> Files, string? Problem = null)
{
    /// <summary>Never throws. Can take very long on a network path: call off the UI thread.</summary>
    public static FolderListing Read(string dir)
    {
        var dirs = new List<string>();
        var files = new List<string>();
        // Attributes come with the directory listing itself: a File.GetAttributes call per entry would cost one
        // extra round trip each on network folders.
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
        };
        try
        {
            var info = new DirectoryInfo(dir);
            foreach (var d in info.EnumerateDirectories("*", options))
                dirs.Add(d.FullName);
            foreach (var f in info.EnumerateFiles("*", options))
                if (!string.Equals(f.Name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) files.Add(f.FullName);
        }
        catch (Exception ex)
        {
            return new(new(), new(), ex is UnauthorizedAccessException or System.Security.SecurityException
                ? L.T("(Access denied)") : L.T("(Not available)"));
        }
        dirs.Sort(StringComparer.CurrentCultureIgnoreCase);
        files.Sort(StringComparer.CurrentCultureIgnoreCase);
        return new(dirs, files);
    }
}
