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
        res["SR.MenuFg"] = _theme.Foreground;
        res["SR.MenuBorder"] = _theme.MenuBorder;
        res["SR.MenuHover"] = _theme.Hover;
        res["SR.MenuHoverFg"] = _theme.HoverForeground ?? _theme.Foreground;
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

    /// <summary>How long opening a folder menu may wait for its contents before it shows "Loading..." instead.</summary>
    private const int QuickListMs = 120;

    /// <summary>
    /// Fills <paramref name="parent"/> with "Open" plus the folder's subfolders and files. The folder is read in the
    /// background: a disconnected network drive can take half a minute to answer. Normal folders are ready at once.
    /// </summary>
    public void FillFolder(ItemsControl parent, string dir)
    {
        parent.Items.Clear();
        parent.Items.Add(Item(L.T("Open"), () => _openPath(dir), bold: true));
        parent.Items.Add(new Separator());

        var reading = Task.Run(() => ReadFolder(dir));
        if (reading.Wait(QuickListMs))
        {
            AddFolderContents(parent, dir, reading.Result);
            return;
        }
        var loading = Item(L.T("Loading..."), null, enabled: false);
        parent.Items.Add(loading);
        reading.ContinueWith(t => parent.Dispatcher.BeginInvoke(() =>
        {
            if (!parent.Items.Contains(loading)) return; // filled again meanwhile
            parent.Items.Remove(loading);
            AddFolderContents(parent, dir, t.Result);
        }), TaskScheduler.Default);
    }

    private sealed record FolderContents(List<string> Folders, List<string> Files, string? Problem);

    /// <summary>Background thread. Never throws.</summary>
    private static FolderContents ReadFolder(string dir)
    {
        var dirs = new List<string>();
        var files = new List<string>();
        // Attributes come with the directory listing itself: the old per-entry File.GetAttributes call
        // cost one extra round trip per item, which froze the menu on large or network-redirected folders.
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
            return new FolderContents(dirs, files, ex is UnauthorizedAccessException or System.Security.SecurityException
                ? L.T("(Access denied)") : L.T("(Not available)"));
        }

        dirs.Sort(StringComparer.CurrentCultureIgnoreCase);
        files.Sort(StringComparer.CurrentCultureIgnoreCase);
        return new FolderContents(dirs, files, null);
    }

    private void AddFolderContents(ItemsControl parent, string dir, FolderContents contents)
    {
        if (contents.Problem != null)
        {
            parent.Items.Add(Item(contents.Problem, null, enabled: false));
            return;
        }
        var (dirs, files, _) = contents;
        int count = 0;
        foreach (var d in dirs)
        {
            if (++count > MaxFolderEntries) break;
            parent.Items.Add(FolderItem(Path.GetFileName(d), d));
        }
        foreach (var f in files)
        {
            if (++count > MaxFolderEntries) break;
            string name = IsShortcut(f) ? Path.GetFileNameWithoutExtension(f) : Path.GetFileName(f);
            string path = f;
            parent.Items.Add(Item(name, () => _openPath(path), iconPath: f));
        }
        if (count > MaxFolderEntries)
            parent.Items.Add(Item(L.T("More..."), () => _openPath(dir)));
        if (dirs.Count == 0 && files.Count == 0)
            parent.Items.Add(Item(L.T("(Empty)"), null, enabled: false));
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
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                string letter = d.Name.TrimEnd('\\');
                string kind = d.DriveType switch
                {
                    DriveType.Fixed => L.T("Local Disk"),
                    DriveType.Removable => L.T("Removable Disk"),
                    DriveType.Network => L.T("Network Drive"),
                    DriveType.CDRom => L.T("DVD Drive"),
                    _ => L.T("Drive"),
                };
                parent.Items.Add(FolderItem($"{kind} ({letter})", d.Name));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Listing drives failed: {ex.Message}");
        }
    }

    private static bool IsShortcut(string f) =>
        f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase);
}
