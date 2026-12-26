using System.IO;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>An entry of the right column.</summary>
internal sealed class RightItemDef
{
    public RightItemDef(string id, string label, int group, Action open, Func<string?>? folder = null, string? iconPath = null)
    {
        Id = id;
        Label = label;
        Group = group;
        Open = open;
        Folder = folder;
        IconPath = iconPath;
    }

    public string Id { get; }
    public string Label { get; }
    /// <summary>Items in different groups are separated by a line.</summary>
    public int Group { get; }
    public Action Open { get; }
    /// <summary>For folder items: resolves the folder path (Menu mode lists its contents).</summary>
    public Func<string?>? Folder { get; }
    public string? IconPath { get; }
    public bool IsComputer => Id == "Computer";
    public bool SupportsMenu => Folder != null || IsComputer;
}

/// <summary>What can be said about a path without waiting for a server.</summary>
internal static class PathCheck
{
    /// <summary>
    /// True for network locations: any file access there can take half a minute when the server doesn't answer, so
    /// it must not happen on the UI thread. Reading the drive type is local and quick.
    /// </summary>
    public static bool MayBlock(string? path) => !string.IsNullOrEmpty(path) && MayBlock(path, TypeOf);

    /// <summary>
    /// True when a file or folder is certainly gone. Network locations and drives that are not connected now (a
    /// server away from the office, an unplugged disk) count as present: they come back.
    /// </summary>
    public static bool IsMissing(string path) => IsMissing(path, TypeOf, p => Directory.Exists(p) || File.Exists(p));

    public static bool MayBlock(string path, Func<string, DriveType> driveType)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        return DriveRoot(path) is { } root && driveType(root) is DriveType.Network or DriveType.Unknown;
    }

    public static bool IsMissing(string path, Func<string, DriveType> driveType, Func<string, bool> exists)
    {
        if (MayBlock(path, driveType)) return false;
        if (DriveRoot(path) is not { } root) return true;
        return driveType(root) != DriveType.NoRootDirectory && !exists(path);
    }

    /// <summary>"C:\" for "C:\folder" and "C:", null for anything without a drive letter.</summary>
    private static string? DriveRoot(string path) =>
        path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) && (path.Length == 2 || path[2] is '\\' or '/') ? path[..2] + '\\' : null;

    private static DriveType TypeOf(string root)
    {
        try { return new DriveInfo(root).DriveType; }
        catch { return DriveType.Unknown; }
    }
}

/// <summary>Definitions of the right column items and user information.</summary>
internal static class RightColumnItems
{
    private static readonly Guid FolderDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    // DoNotVerify / KF_FLAG_DONT_VERIFY: these folders are often redirected to a server. By default Windows checks
    // that the folder is there, which takes the UI thread half a minute when the server doesn't answer.
    private const uint KF_FLAG_DONT_VERIFY = 0x4000;

    private static string? DownloadsPath()
    {
        IntPtr p = IntPtr.Zero;
        try
        {
            var id = FolderDownloads;
            if (Native.SHGetKnownFolderPath(ref id, KF_FLAG_DONT_VERIFY, IntPtr.Zero, out p) == 0
                && System.Runtime.InteropServices.Marshal.PtrToStringUni(p) is { Length: > 0 } path) return path;
        }
        catch { }
        finally
        {
            if (p != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p);
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static Func<string?> Special(Environment.SpecialFolder f) => () =>
    {
        var p = Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrEmpty(p) ? null : p;
    };

    private static Action OpenFolder(Func<string?> path) => () =>
    {
        var p = path();
        if (!string.IsNullOrEmpty(p)) Launcher.OpenFolder(p);
    };

    public static readonly RightItemDef[] All = BuildAll();

    private static RightItemDef[] BuildAll()
    {
        var user = Special(Environment.SpecialFolder.UserProfile);
        var docs = Special(Environment.SpecialFolder.MyDocuments);
        var pics = Special(Environment.SpecialFolder.MyPictures);
        var music = Special(Environment.SpecialFolder.MyMusic);
        var videos = Special(Environment.SpecialFolder.MyVideos);
        Func<string?> downloads = DownloadsPath;
        string sys = Environment.SystemDirectory;

        return new[]
        {
            new RightItemDef("UserFolder", UserInfo.DisplayNameOrUser, 0, OpenFolder(user), user),
            new RightItemDef("Documents", L.T("Documents"), 0, OpenFolder(docs), docs),
            new RightItemDef("Pictures", L.T("Pictures"), 0, OpenFolder(pics), pics),
            new RightItemDef("Music", L.T("Music"), 0, OpenFolder(music), music),
            new RightItemDef("Videos", L.T("Videos"), 0, OpenFolder(videos), videos),
            new RightItemDef("Downloads", L.T("Downloads"), 0, OpenFolder(downloads), downloads),
            new RightItemDef("Computer", L.T("This PC"), 1, () => Launcher.Explorer("shell:MyComputerFolder")),
            new RightItemDef("Network", L.T("Network"), 1, () => Launcher.Explorer("shell:NetworkPlacesFolder")),
            new RightItemDef("ControlPanel", L.T("Control Panel"), 2, () => Launcher.Launch(System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"))),
            new RightItemDef("Settings", L.T("Settings"), 2, () => Launcher.Launch("ms-settings:")),
            new RightItemDef("DevicesAndPrinters", L.T("Devices and Printers"), 2,
                () => Launcher.Explorer("shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}")),
            new RightItemDef("DefaultPrograms", L.T("Default Programs"), 2,
                () => Launcher.Launch(System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"), "/name Microsoft.DefaultPrograms")),
            new RightItemDef("Run", L.T("Run..."), 3, () => Launcher.Explorer("shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}")),
        };
    }

    /// <summary>Mode for an item id; ids missing from the settings use the defaults.</summary>
    public static RightItemMode ModeFor(StartMenuSettings s, string id)
    {
        if (s.RightColumn != null && s.RightColumn.TryGetValue(id, out var m)) return m;
        return Defaults.TryGetValue(id, out var d) ? d : RightItemMode.Hidden;
    }

    private static readonly Dictionary<string, RightItemMode> Defaults = new StartMenuSettings().RightColumn;
}

/// <summary>Current user's display name and account picture.</summary>
internal static class UserInfo
{
    private static string? _displayName;

    public static string DisplayNameOrUser => _displayName ?? Environment.UserName;

    /// <summary>Resolves the display name (may hit the network for domain accounts). Call off the UI thread.</summary>
    public static void ResolveDisplayName()
    {
        try
        {
            uint size = 0;
            Native.GetUserNameEx(Native.NameDisplay, null, ref size);
            if (size == 0 || size > 1024) return;
            var sb = new StringBuilder((int)size + 1);
            if (Native.GetUserNameEx(Native.NameDisplay, sb, ref size))
            {
                var s = sb.ToString().Trim();
                if (s.Length > 0) _displayName = s;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"GetUserNameEx failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Width in pixels to decode the account picture at, for its size in the menu and the scaling of the screen. Never
    /// less than the 96 that fit a screen at 100%, never more than the largest picture Windows keeps.
    /// </summary>
    public static int AccountPicturePixels(double logicalSize, double scale) =>
        (int)Math.Clamp(Math.Ceiling(logicalSize * scale), 96, 448);

    /// <summary>Path of the account picture, if Windows has one for this user.</summary>
    public static string? AccountPicturePath()
    {
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            if (sid == null) return null;
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            foreach (var name in new[] { "Image192", "Image240", "Image96", "Image448", "Image208" })
            {
                if (key?.GetValue(name) is string p && File.Exists(p)) return p;
            }
        }
        catch { }
        try
        {
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\User Account Pictures\user-192.png");
            if (File.Exists(fallback)) return fallback;
        }
        catch { }
        return null;
    }
}
