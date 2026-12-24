using System.Collections;
using Microsoft.Win32;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// Programs inherit this process's environment variables, and this process runs for weeks. Without this, a program
/// started from the menu would not see a PATH entry that an installer added after sign-in (Explorer refreshes its own
/// copy). Only variables whose definition changed since EzShell started are touched, so values that Windows sets per
/// session or per process (USERNAME, SESSIONNAME...) stay as they are.
/// </summary>
internal static class ShellEnvironment
{
    private const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string UserKey = "Environment";

    private static readonly object Gate = new();
    private static Dictionary<string, string>? s_known;

    /// <summary>
    /// The first call only remembers the definitions; later calls apply what changed since. Two small registry reads,
    /// so it runs before each launch and nothing has to listen for changes.
    /// </summary>
    public static void Refresh()
    {
        try
        {
            lock (Gate)
            {
                var process = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry v in Environment.GetEnvironmentVariables())
                    process[(string)v.Key] = (string?)v.Value ?? "";
                var now = Merge(Read(Registry.LocalMachine, MachineKey), Read(Registry.CurrentUser, UserKey), process);
                var before = s_known ?? now;
                s_known = now;
                foreach (var (name, value) in Changes(before, now)) Environment.SetEnvironmentVariable(name, value);
            }
        }
        catch (Exception ex) { Log.Warn("Refreshing the environment variables failed: " + ex.Message); }
    }

    /// <summary>
    /// The variables Windows would define at sign-in: the user's replace the machine's, except PATH, where the user's
    /// entries follow the machine's. %NAME% is resolved from these variables first, then from <paramref name="process"/>.
    /// </summary>
    internal static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> machine,
        IReadOnlyDictionary<string, string> user, IReadOnlyDictionary<string, string> process)
    {
        var raw = new Dictionary<string, string>(machine, StringComparer.OrdinalIgnoreCase);
        raw.Remove("USERNAME"); // "SYSTEM" there: meant for services
        foreach (var (name, value) in user)
            raw[name] = name.Equals("Path", StringComparison.OrdinalIgnoreCase) && raw.TryGetValue(name, out var first) && first.Length > 0
                ? first.TrimEnd(';') + ";" + value
                : value;

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in raw) result[name] = Expand(name, value, depth: 0);
        return result;

        string Expand(string self, string value, int depth)
        {
            int start = value.IndexOf('%');
            if (start < 0 || depth > 5) return value;
            var text = new System.Text.StringBuilder(value, 0, start, value.Length + 64);
            while (true)
            {
                int end = value.IndexOf('%', start + 1);
                if (end < 0) return text.Append(value, start, value.Length - start).ToString();
                string name = value[(start + 1)..end];
                string? found = !name.Equals(self, StringComparison.OrdinalIgnoreCase) && raw.TryGetValue(name, out var r)
                    ? Expand(name, r, depth + 1)
                    : process.GetValueOrDefault(name);
                if (found == null)
                {
                    // Not a variable: keep the text. Its closing % may open the next one.
                    text.Append(value, start, end - start);
                    start = end;
                    continue;
                }
                text.Append(found);
                start = value.IndexOf('%', end + 1);
                if (start < 0) return text.Append(value, end + 1, value.Length - end - 1).ToString();
                text.Append(value, end + 1, start - end - 1);
            }
        }
    }

    /// <summary>What to set (or remove: null) to get from one set of definitions to the next.</summary>
    internal static List<(string Name, string? Value)> Changes(IReadOnlyDictionary<string, string> before,
        IReadOnlyDictionary<string, string> after)
    {
        var changes = new List<(string, string?)>();
        foreach (var (name, value) in after)
            if (!before.TryGetValue(name, out var old) || old != value) changes.Add((name, value));
        foreach (var name in before.Keys)
            if (!after.ContainsKey(name)) changes.Add((name, null));
        return changes;
    }

    private static Dictionary<string, string> Read(RegistryKey root, string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var key = root.OpenSubKey(path);
        if (key == null) return values;
        foreach (var name in key.GetValueNames())
            if (name.Length > 0 && key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s)
                values[name] = s;
        return values;
    }
}
