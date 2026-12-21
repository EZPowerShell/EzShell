using System.IO;
using System.Text.Json;
using EzShell.Core;

namespace EzShell.Settings;

/// <summary>Checks an imported settings file, and keeps pins right when an import is undone. No UI.</summary>
internal static class SettingsImport
{
    private static readonly string[] Sections =
        { nameof(AppSettings.General), nameof(AppSettings.StartMenu), nameof(AppSettings.Taskbar), nameof(AppSettings.Explorer) };

    /// <summary>
    /// Reads an exported settings file. Stricter than loading settings.json: whatever a file leaves out becomes a
    /// default, so an unrelated or partial file would silently reset the rest. Throws InvalidDataException with a
    /// message for the user.
    /// </summary>
    public static AppSettings Parse(string text)
    {
        try
        {
            using (var doc = JsonDocument.Parse(text))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException(L.T("This doesn't look like an EzShell settings file."));
                // Same letter-case rule as AppSettings.JsonOptions, which reads the file below.
                var present = doc.RootElement.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                int found = Sections.Count(present.Contains);
                if (found == 0) throw new InvalidDataException(L.T("This doesn't look like an EzShell settings file."));
                if (found < Sections.Length) throw new InvalidDataException(L.T("The file is missing some of the settings, so nothing was imported."));
            }
            return JsonSerializer.Deserialize<AppSettings>(text, AppSettings.JsonOptions)?.Normalize()
                ?? throw new InvalidDataException(L.T("The file is empty."));
        }
        catch (JsonException ex)
        {
            Log.Warn("Import: " + ex.Message);
            throw new InvalidDataException(ex.Path is { Length: > 2 } path
                ? L.F("The file has a value EzShell doesn't know ({0}). It may come from a newer version.", path.TrimStart('$', '.'))
                : L.T("The file is damaged."));
        }
    }

    /// <summary>
    /// The pins of an earlier state (<paramref name="target"/>) after pins were changed in the Start menu from
    /// <paramref name="before"/> to <paramref name="after"/>: undoing to that state must keep the pins the user
    /// added, removed or reordered there, but still bring back pins an import replaced.
    /// </summary>
    public static List<string> CarryPins(IReadOnlyList<string> before, IReadOnlyList<string> after, IReadOnlyList<string> target)
    {
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        if (target.SequenceEqual(before, ignoreCase)) return after.ToList();
        var removed = before.Except(after, ignoreCase).ToHashSet(ignoreCase);
        return target.Where(p => !removed.Contains(p))
            .Concat(after.Except(before, ignoreCase)).Distinct(ignoreCase).ToList();
    }
}
