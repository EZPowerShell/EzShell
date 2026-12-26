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

    /// <summary>
    /// Replaces the user's profile folder, which usually holds their name, with %UserProfile%: people attach the log
    /// to public bug reports. Only where the folder's name ends there, so C:\Users\Al leaves C:\Users\Alice alone.
    /// </summary>
    internal static string Redact(string text, string profile)
    {
        profile = profile.TrimEnd('\\', '/');
        if (profile.Length <= 2) return text; // none, or only a drive: nothing personal to hide
        foreach (var path in new[] { profile, profile.Replace('\\', '/') }.Distinct())
        {
            for (int at = 0; (at = text.IndexOf(path, at, StringComparison.OrdinalIgnoreCase)) >= 0;)
            {
                if (!NameEndsAt(text, at + path.Length)) { at += path.Length; continue; }
                text = string.Concat(text.AsSpan(0, at), ProfileName, text.AsSpan(at + path.Length));
                at += ProfileName.Length;
            }
        }
        return text;
    }

    private const string ProfileName = "%UserProfile%";

    private static bool NameEndsAt(string text, int i)
    {
        if (i >= text.Length) return true;
        switch (text[i])
        {
            case '\\' or '/' or '"' or '\'' or ':' or ';' or ',' or ')' or ']' or '>' or '|' or '\r' or '\n' or '\t':
                return true;
            case '.': // the end of a sentence, not "Al.DESKTOP"
                return i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]);
            case ' ':
                // Folder names may have spaces: in "C:\Users\Al Smith\x" the name goes on. It did if a separator
                // comes before anything that would end a path.
                int next = text.IndexOfAny(['\\', '/', ':', '"', '\'', '\r', '\n'], i);
                return next < 0 || text[next] is not ('\\' or '/');
            default:
                return false;
        }
    }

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
                // Here, so it covers every line, also the paths inside exception texts.
                message = Redact(message, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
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
