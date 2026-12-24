namespace EzShell.StartMenu;

/// <summary>Order of the pinned programs.</summary>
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
}
