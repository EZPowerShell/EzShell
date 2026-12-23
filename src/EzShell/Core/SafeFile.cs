using System.IO;
using System.Text;

namespace EzShell.Core;

/// <summary>
/// Reads and replaces small files that must not get lost: waits out the brief locks of antivirus, backup and
/// indexing tools, and never leaves a half-written file after a crash or power loss.
/// </summary>
internal static class SafeFile
{
    /// <summary>Throws IOException / UnauthorizedAccessException when the file stays locked for <paramref name="seconds"/>.</summary>
    public static string Read(string path, int seconds = 1) => Retry(seconds, () =>
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        Retry(1, () =>
        {
            using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
            fs.Write(Encoding.UTF8.GetBytes(text));
            // Without this Windows may record the rename before the content: after a power loss the file is all zeros.
            fs.Flush(flushToDisk: true);
            return true;
        });
        Retry(1, () =>
        {
            if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
            else File.Move(tmp, path);
            return true;
        });
    }

    private static T Retry<T>(int seconds, Func<T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (attempt < seconds * 10 && ex is IOException or UnauthorizedAccessException
                && ex is not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(100);
            }
        }
    }
}
