using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace EzShell.StartMenu;

/// <summary>Reads what a .lnk file points to, without resolving it (no disk search, no dialogs). STA thread.</summary>
internal sealed class ShortcutReader : IDisposable
{
    private const uint SLGP_RAWPATH = 4;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        // Only the first method is used; the rest of the interface follows it.
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
    }

    private object? _link;

    public ShortcutReader()
    {
        try
        {
            if (Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")) is { } type)
                _link = Activator.CreateInstance(type);
        }
        catch { }
    }

    /// <summary>The target file, or null (not a file shortcut, Store app link, unreadable).</summary>
    public string? Target(string lnk)
    {
        if (_link == null || !lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            ((IPersistFile)_link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            if (((IShellLinkW)_link).GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP_RAWPATH) != 0 || sb.Length == 0) return null;
            return Environment.ExpandEnvironmentVariables(sb.ToString());
        }
        catch { return null; }
    }

    /// <summary>Programs that only start something else: their name says nothing about the shortcut.</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    { "rundll32", "msiexec", "explorer", "wscript", "cscript", "javaw", "conhost", "update" };

    /// <summary>"C:\...\WINWORD.EXE" -> "winword", so the program is found by the name people type in Run.</summary>
    internal static string? ExeKeyword(string? target)
    {
        if (target == null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        string name = target[(target.LastIndexOf('\\') + 1)..^4].ToLowerInvariant();
        return name.Length < 2 || Hosts.Contains(name) || name.StartsWith("unins", StringComparison.Ordinal) ? null : name;
    }

    public void Dispose()
    {
        if (_link != null && Marshal.IsComObject(_link)) try { Marshal.FinalReleaseComObject(_link); } catch { }
        _link = null;
    }
}
