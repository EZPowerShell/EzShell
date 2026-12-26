using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace EzShell.Core;

/// <summary>Tiny file logger: %AppData%\EzShell\ezshell.log (rotated at 1 MB).</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(AppSettings.DataDir, "ezshell.log");
    private static long _size = -1;      // tracked in memory: no FileInfo / stat per line
    private static bool _dirReady;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    /// <summary>Compiled out of Release builds entirely (arguments are not even evaluated).</summary>
    [Conditional("DEBUG")]
    public static void Debug(string message) => Write("DEBUG", message);

    /// <summary>The same in every region: not the user's calendar (a Thai PC would write the year 2569) or time separator.</summary>
    internal static string Stamp(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                if (!_dirReady) { Directory.CreateDirectory(AppSettings.DataDir); _dirReady = true; }
                if (_size < 0) _size = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;
                if (_size > MaxBytes)
                {
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                    _size = 0;
                }
                var line = $"{Stamp(DateTime.Now)} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(FilePath, line);
                _size += line.Length + 8; // close enough (UTF-8 may be a bit larger for non-ASCII)
            }
        }
        catch
        {
            // Logging must never crash the app.
            _size = -1;
            _dirReady = false;
        }
    }
}
