using System.IO;
using System.Text;

namespace EzShell.Core;

/// <summary>
/// Reads and writes the small JSON files that must survive a crash, a power loss and another program briefly
/// holding them open (settings.json, backup.json).
/// </summary>
internal static class DurableFile
{
    /// <summary>
    /// Reads a file, retrying for about two seconds while antivirus, backup or sync tools have it locked.
    /// Null when it doesn't exist; throws IOException / UnauthorizedAccessException when it stays unreadable.
    /// </summary>
    public static string? ReadAllText(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 20) throw;
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>
    /// Replaces a file through a temporary one, so a crash mid-write leaves the old or the new text, never half of
    /// one. With <paramref name="keepPrevious"/>, the replaced file is kept there.
    /// </summary>
    public static void WriteAllText(string path, string text, string? keepPrevious = null)
    {
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(Encoding.UTF8.GetBytes(text));
            // On disk before the swap: the rename can otherwise reach the disk before the data does, and a power
            // loss then leaves a file full of zeros under the real name.
            fs.Flush(flushToDisk: true);
        }
        // File.Replace fails while a scanner has either file open. Retry for about a second before giving up.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, keepPrevious, ignoreMetadataErrors: true);
                else File.Move(tmp, path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10) throw;
                Thread.Sleep(100);
            }
        }
    }
}
