using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// The files last opened with a program, from Windows' own per-program list (what taskbar jump lists show under
/// "Recent"). Pinned files and program tasks are not available: Windows has no documented way to read them. Empty
/// when "Show recently opened items in ... Jump Lists" is off in Windows.
/// </summary>
internal static class RecentFiles
{
    public const int Max = 10;
    private const int ADLT_RECENT = 0;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig]
        int GetList(int listType, uint wanted, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? list);
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        [PreserveSig]
        int GetAt(uint index, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, in Guid handler, in Guid riid, out IntPtr result);
        void GetParent(out IntPtr parent);
        [PreserveSig]
        int GetDisplayName(uint kind, out IntPtr name);
    }

    /// <summary>
    /// The program to open the files with; null = whatever Windows opens them with. A shortcut to a launcher (with
    /// arguments, or made by Windows Installer) doesn't say which program really opens files.
    /// </summary>
    public static string? ProgramFor(AppEntry e)
    {
        string? exe = e.ExeName == null ? null : e.Kind switch { AppKind.Shortcut => e.Link?.Path, AppKind.Program => e.Path, _ => null };
        return exe != null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Environment.ExpandEnvironmentVariables(exe) : null;
    }

    /// <summary>
    /// Reads the lists of several programs in one go and calls <paramref name="done"/> on the reading thread.
    /// Programs without any files are left out.
    /// </summary>
    public static void Read(IReadOnlyCollection<string> appIds, Action<Dictionary<string, List<string>>> done)
    {
        var thread = new Thread(() =>
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var type = Type.GetTypeFromCLSID(new Guid("86bec222-30f2-47e0-9f25-60d11cd75c28"));
            foreach (var id in type == null ? [] : appIds)
            {
                try
                {
                    var files = Read(type!, id);
                    if (files.Count > 0) result[id] = files;
                }
                catch (Exception ex) { Log.Debug($"No recent files for '{id}': {ex.Message}"); }
            }
            done(result);
        }) { IsBackground = true, Name = "EzShell recent files" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static List<string> Read(Type type, string appId)
    {
        var files = new List<string>();
        object lists = Activator.CreateInstance(type)!;
        object? array = null;
        try
        {
            var documents = (IApplicationDocumentLists)lists;
            documents.SetAppID(appId);
            if (documents.GetList(ADLT_RECENT, Max * 2, typeof(IObjectArray).GUID, out array) != 0 || array == null) return files;
            var items = (IObjectArray)array;
            items.GetCount(out uint count);
            for (uint i = 0; i < count && files.Count < Max; i++)
            {
                // Entries are shell items or links; only files on disk are offered.
                if (items.GetAt(i, typeof(IShellItem).GUID, out object? item) != 0 || item == null) continue;
                try
                {
                    if (((IShellItem)item).GetDisplayName(SIGDN_FILESYSPATH, out IntPtr name) != 0) continue;
                    string? path = Marshal.PtrToStringUni(name);
                    Marshal.FreeCoTaskMem(name);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!PathCheck.IsMissing(path)) files.Add(path);
                }
                finally { Marshal.FinalReleaseComObject(item); }
            }
            return files;
        }
        finally
        {
            if (array != null) Marshal.FinalReleaseComObject(array);
            Marshal.FinalReleaseComObject(lists);
        }
    }
}
