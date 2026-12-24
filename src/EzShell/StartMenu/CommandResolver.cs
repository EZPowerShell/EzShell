using System.IO;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>What the search text would run or open.</summary>
/// <param name="IsLikely">The text can hardly mean anything else (a path, a command with arguments).</param>
/// <param name="Program">The program file it runs; null for folders, files and addresses.</param>
internal sealed record CommandMatch(AppEntry Entry, bool IsLikely, string? Program = null)
{
    /// <summary>A result starts the same program, so offering it again would only repeat it.</summary>
    public bool Repeats(AppEntry e)
    {
        if (Program == null || Entry.Arguments != null) return false;
        string name = AppEntry.Fold(AppEntry.WithoutProgramExtension(Program[(Program.LastIndexOf('\\') + 1)..]));
        return e.ExeName == name || e.SearchName == name;
    }

    /// <summary>
    /// Whether it goes above the results. The name of a program alone ("help", "find") can also be how someone
    /// searches: then a result with a word that starts like that comes first. So does any result for a program with
    /// arguments: "powershell 7" is the name of a program, not Windows PowerShell started with a 7.
    /// </summary>
    public bool GoesFirst(string text, IEnumerable<AppEntry> results)
    {
        if (Entry.Arguments != null) return IsLikely && !results.Any();
        if (IsLikely) return true;
        if (Program == null) return false;
        string q = AppEntry.WithoutProgramExtension(AppEntry.Fold(text.Trim()));
        return !results.Any(e => e.SearchName.StartsWith(q, StringComparison.Ordinal) || e.ExeName == q
            || e.Words.Any(w => w.StartsWith(q, StringComparison.Ordinal)) || e.Keywords.Contains(q));
    }
}

/// <summary>
/// Turns search text into something to run, like the Windows 7 search box: programs in the search path or registered
/// with Windows ("ping", "winword"), folders and files ("C:\", "%temp%"), network paths, and web or settings addresses.
/// </summary>
internal static class CommandResolver
{
    private static readonly string[] Extensions = { ".exe", ".com", ".bat", ".cmd", ".msc", ".cpl" };
    private static readonly string[] Schemes = { "http://", "https://", "ms-settings:", "shell:", "mailto:" };

    /// <summary>
    /// Icon of everything that is not on this PC. While a server name is being typed, loading the real icon would
    /// contact every half-typed name, and Windows can send the user's sign-in along.
    /// </summary>
    private static string NeutralIcon => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static CommandMatch? Resolve(string text)
    {
        text = text.Trim();
        if (text.Length < 2) return null;
        try
        {
            if (Schemes.Any(s => text.Length > s.Length && text.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                return new CommandMatch(new AppEntry(L.F("Open {0}", text), text, AppKind.Command, iconPath: NeutralIcon), IsLikely: true);

            var (name, args) = Split(Environment.ExpandEnvironmentVariables(text));
            // Nothing is looked up on a server, so only the text can tell a program with arguments from a path with spaces.
            if (args.Length > 0 && IsPath(name) && PathCheck.MayBlock(name)
                && (text[0] == '"' || Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)))
                return Run(text, name, args, name) with { IsLikely = true };

            string expanded = Environment.ExpandEnvironmentVariables(text).Trim('"');
            if (IsPath(expanded) && Exists(expanded))
                return new CommandMatch(new AppEntry(L.F("Open {0}", text), expanded, AppKind.Command, iconPath: Icon(expanded)), IsLikely: true);

            if (IsPath(name))
                return args.Length > 0 && Exists(name) ? Run(text, name, args, name) with { IsLikely = true } : null;
            if (name.Length < 2 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            return FindProgram(name) is { } found ? Run(text, found.Target, args, found.File) : null;
        }
        catch (Exception ex)
        {
            Log.Debug($"Reading the search text as a command failed: {ex.GetType().Name}");
            return null;
        }
    }

    private static CommandMatch Run(string text, string target, string args, string file) =>
        new(new AppEntry(L.F("Run {0}", text), target, AppKind.Command, args.Length > 0 ? args : null, Icon(file)),
            LooksLikeArguments(args), file);

    private static string Icon(string path) => PathCheck.MayBlock(path) ? NeutralIcon : path;

    /// <summary>First word (or quoted part) and the rest.</summary>
    internal static (string Name, string Args) Split(string text)
    {
        text = text.Trim();
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            return end < 0 ? (text[1..], "") : (text[1..end], text[(end + 1)..].Trim());
        }
        int space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }

    /// <summary>
    /// Several words can be a command ("ping 1.1.1.1") or a search that starts with a command's name ("find my tax
    /// letter"): only arguments that look like some put the command first.
    /// </summary>
    internal static bool LooksLikeArguments(string args) =>
        args.Length > 0 && (args[0] is '/' or '-' or '"' or '%' || char.IsAsciiDigit(args[0]) || args.IndexOfAny(new[] { '\\', ':', '.' }) >= 0);

    /// <summary>"C:", "C:\..." or "\\server...".</summary>
    internal static bool IsPath(string s) =>
        s.StartsWith(@"\\", StringComparison.Ordinal) ? s.Length > 2 && s[2] != '\\'
            : s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == ':' && (s.Length == 2 || s[2] is '\\' or '/');

    /// <summary>Network locations are offered without looking: that would freeze the menu when one is offline.</summary>
    private static bool Exists(string path) => PathCheck.MayBlock(path) || File.Exists(path) || Directory.Exists(path);

    private static (string Target, string File)? FindProgram(string name)
    {
        bool hasExtension = Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        string exe = hasExtension ? name : name + ".exe";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            if (key?.GetValue(null) is string file && file.Trim('"', ' ') is { Length: > 0 } path)
                return (exe, Environment.ExpandEnvironmentVariables(path)); // by name: Windows adds the program's own search path
        }
        foreach (var dir in SearchDirectories())
            foreach (var ext in hasExtension ? new[] { "" } : Extensions)
            {
                string file = Path.Combine(dir, name + ext);
                if (File.Exists(file)) return (file, file);
            }
        return null;
    }

    private static IEnumerable<string> SearchDirectories()
    {
        yield return Environment.SystemDirectory;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = part.Trim(' ', '"');
            if (IsPath(dir) && !PathCheck.MayBlock(dir)) yield return dir;
        }
    }
}
