using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>The pinned programs: their order, and what the menu says while the list with them is empty.</summary>
internal static class PinList
{
    /// <summary>Puts <paramref name="path"/> before the item now at <paramref name="index"/>. False if nothing changes.</summary>
    public static bool Move(List<string> order, string path, int index)
    {
        int old = order.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (old >= 0)
        {
            if (index == old || index == old + 1) return false;
            path = order[old];
            order.RemoveAt(old);
            if (old < index) index--;
        }
        order.Insert(Math.Clamp(index, 0, order.Count), path);
        return true;
    }

    /// <summary>Whether the menu lists recent programs, below the pinned ones.</summary>
    public static bool RecentsOn(StartMenuSettings s) => s is { ShowRecentPrograms: true, RecentProgramsCount: > 0 };

    /// <summary>
    /// The text in place of the pinned and recent programs while there are none; empty if there is nothing to say. With
    /// recent programs and All Programs both hidden no program is in sight to right-click: only search results could be
    /// pinned, which the text doesn't say.
    /// </summary>
    public static string EmptyHint(StartMenuSettings s)
    {
        bool canPin = s.ShowPinned && s.ShowAllPrograms;
        if (!RecentsOn(s)) return canPin ? L.T("Right-click a program to pin it here.") : "";
        return canPin
            ? L.T("Programs you open from this menu appear here.\n\nRight-click a program in All Programs to pin it.")
            : L.T("Programs you open from this menu appear here.");
    }
}
