using System.IO;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>What the search text would run. <paramref name="IsLikely"/>: put it above other results.</summary>
internal sealed record CommandMatch(AppEntry Entry, bool IsLikely);

/// <summary>
/// Turns search text into something to run, like the Windows 7 search box: programs on the PATH or in App Paths
/// ("cmd", "winword"), folders and files ("C:\", "%temp%"), network paths and web or settings addresses.
/// </summary>
internal static class CommandResolver
{
    private static readonly string[] Extensions = { ".exe", ".com", ".bat", ".cmd", ".msc", ".cpl" };
    private static readonly string[] Schemes = { "http://", "https://", "ms-settings:", "shell:", "mailto:" };

    public static CommandMatch? Resolve(string text)
    {
        text = text.Trim();
        if (text.Length < 2) return null;
        try
        {
            if (Schemes.Any(s => text.Length > s.Length && text.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                return new CommandMatch(Open(text, text), true);

            string expanded = Environment.ExpandEnvironmentVariables(text).Trim('"');
            if (IsPath(expanded))
            {
                if (PathExists(expanded)) return new CommandMatch(Open(text, expanded), true);
            }

            var (name, args) = Split(Environment.ExpandEnvironmentVariables(text));
            if (IsPath(name))
                return args.Length > 0 && PathExists(name) ? new CommandMatch(Run(text, name, args, name), true) : null;
            if (name.Length < 2 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            if (FindProgram(name) is not { } found) return null;
            return new CommandMatch(Run(text, found.target, args, found.file), args.Length == 0 || LooksLikeArguments(args));
        }
        catch (Exception ex)
        {
            Log.Debug($"Resolving a search as a command failed: {ex.Message}");
            return null;
        }
    }

    private static AppEntry Open(string label, string target) => new(L.F("Open {0}", label), target, AppKind.Command);

    private static AppEntry Run(string label, string target, string args, string icon) =>
        new(L.F("Run {0}", label), target, AppKind.Command, args.Length > 0 ? args : null, icon);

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
    /// Several words can be a command ("ping 1.1.1.1") or just a search that starts with a command's name
    /// ("find my tax letter"): only arguments that look like arguments put the command first.
    /// </summary>
    internal static bool LooksLikeArguments(string args) =>
        args.Length > 0 && (args[0] is '/' or '-' or '"' or '%' || char.IsAsciiDigit(args[0]) || args.IndexOfAny(new[] { '\\', ':', '.' }) >= 0);

    internal static bool IsPath(string s) =>
        s.StartsWith(@"\\", StringComparison.Ordinal) ? s.Length > 2 && s[2] != '\\'
        : s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] == '\\'
          || s.Length == 2 && char.IsAsciiLetter(s[0]) && s[1] == ':';

    /// <summary>Network locations are offered unchecked: asking for one that is offline would freeze the menu.</summary>
    private static bool PathExists(string path) =>
        StartMenuWindow.IsNetworkFolder(path) ? path.TrimEnd('\\').Length > 2 : File.Exists(path) || Directory.Exists(path);

    private static (string target, string file)? FindProgram(string name)
    {
        bool hasExtension = Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        string exe = hasExtension ? name : name + ".exe";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            if (key?.GetValue(null) is string file && file.Trim('"') is { Length: > 0 } path)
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
            string dir = part.Trim().Trim('"');
            if (IsPath(dir) && !StartMenuWindow.IsNetworkFolder(dir)) yield return dir;
        }
    }
}
