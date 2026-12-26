using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EzShell.Core;

/// <summary>An exported settings file, made fit for this PC. The counts say what was left out.</summary>
public sealed record SettingsImport(AppSettings Settings, int NetworkItems, int UnknownValues)
{
    /// <summary>Throws InvalidDataException, with a message for the user, unless the text is an exported settings file.</summary>
    public static SettingsImport Read(string text, AppSettings current)
    {
        // Any other JSON file would load as all defaults and silently reset everything. An export has always had
        // the four sections and these two values, also from before the app was called EzShell.
        JsonNode? root = null;
        // Names may have other capitals, as in settings.json itself (AppSettings.JsonOptions).
        try { root = JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }); } catch (JsonException) { }
        bool Has(string section, string? name = null) =>
            root is JsonObject o && o[section] is JsonObject s && (name == null || s.ContainsKey(name));
        if (!Has("General", "RunAtStartup") || !Has("StartMenu", "WinKeyOpens") || !Has("Taskbar") || !Has("Explorer"))
            throw new InvalidDataException(L.T("This isn't a settings file exported from EzShell."));

        var unknown = new List<string>();
        var s = AppSettings.Parse(text, unknown) ?? throw new InvalidDataException(L.T("The file is damaged."));

        // How EzShell starts, updates and what may control it stays as it is on this PC: the file may come from
        // another PC, or from someone else.
        var here = current.General;
        s.General.RunAtStartup = here.RunAtStartup;
        s.General.ShowTrayIcon = here.ShowTrayIcon;
        s.General.FirstRunCompleted = here.FirstRunCompleted;
        s.General.AcceptAutomatedInput = here.AcceptAutomatedInput;
        s.General.CheckForUpdates = here.CheckForUpdates;
        s.General.UpdateChannel = here.UpdateChannel;

        // Importing is the user's choice, so the file's Explorer page values win. One it leaves out keeps what
        // Windows uses now, which the switches already show.
        foreach (var prop in typeof(ExplorerSettings).GetProperties())
            if (prop.CanWrite && prop.GetValue(s.Explorer) == null) prop.SetValue(s.Explorer, prop.GetValue(current.Explorer));
        // From an older Windows; its switch can't be turned on here either.
        if (s.Explorer.ClassicAltTab == true && !SystemInfo.HasClassicAltTab) s.Explorer.ClassicAltTab = current.Explorer.ClassicAltTab;

        int network = s.StartMenu.PinnedItems.RemoveAll(p => !IsOnThisPc(p))
            + s.StartMenu.CustomFolders.RemoveAll(f => !IsOnThisPc(f.Path));
        return new SettingsImport(s, network, unknown.Count);
    }

    /// <summary>
    /// A path with a drive letter, or a Store app. Not \\server\share (in any of its spellings): just looking at one
    /// contacts that server and can send it the user's sign-in, and the Start menu looks at every pin.
    /// </summary>
    public static bool IsOnThisPc(string path) =>
        Regex.IsMatch(Environment.ExpandEnvironmentVariables(path.Trim()), @"^([A-Za-z]:[\\/]|shell:AppsFolder\\)", RegexOptions.IgnoreCase);

    /// <summary>What to tell the user was left out, or null when everything was imported.</summary>
    public string? LeftOutMessage
    {
        get
        {
            var parts = new List<string>();
            if (NetworkItems > 0)
                parts.Add(NetworkItems == 1
                    ? L.T("1 pinned program or folder was left out, because it is on a network. Add it again on this PC if you need it.")
                    : L.F("{0} pinned programs or folders were left out, because they are on a network. Add them again on this PC if you need them.", NetworkItems));
            if (UnknownValues > 0)
                parts.Add(UnknownValues == 1
                    ? L.T("1 setting in the file isn't known to this version of EzShell, so the default is used instead.")
                    : L.F("{0} settings in the file aren't known to this version of EzShell, so the default is used instead.", UnknownValues));
            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }
    }
}
