using System.IO;
using System.Runtime.InteropServices;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// The files last opened with a program, from Windows' own per-program list (what taskbar jump lists show under
/// "Recent"). Pinned files and program tasks are not available: Windows has no documented way to read them.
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

    /// <summary>Reads the lists of several programs in one go. Programs without any files are left out.</summary>
    public static Task<Dictionary<string, List<string>>> ReadAsync(IReadOnlyCollection<string> appIds) =>
        StaThread.Run(() =>
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var type = Type.GetTypeFromCLSID(new Guid("86bec222-30f2-47e0-9f25-60d11cd75c28"));
            if (type == null) return result;
            foreach (var id in appIds)
            {
                try
                {
                    var files = Read(type, id);
                    if (files.Count > 0) result[id] = files;
                }
                catch (Exception ex) { Log.Debug($"No recent files for '{id}': {ex.Message}"); }
            }
            return result;
        }, "EzShell recent files");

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
                    if (StartMenuWindow.IsNetworkFolder(path) || File.Exists(path) || Directory.Exists(path)) files.Add(path);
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
