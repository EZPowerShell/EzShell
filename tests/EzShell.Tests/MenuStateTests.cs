using EzShell.StartMenu;

namespace EzShell.Tests;

/// <summary>New programs and the order of the pinned ones.</summary>
internal static class MenuStateTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Dictionary<string, DateTime?> Known(params string[] paths)
    {
        Dictionary<string, DateTime?>? known = null;
        NewPrograms.Merge(ref known, paths, Now);
        return known!;
    }

    [Test]
    public static void Only_a_program_added_later_is_new()
    {
        var known = Known("a", "b");
        Check.Equal(false, NewPrograms.IsNew(known, "a", Now), "in the first list");
        Check.True(NewPrograms.Merge(ref known!, ["A", "b", "c"], Now), "c was not known");
        Check.Equal(true, NewPrograms.IsNew(known, "C", Now), "added later");
        Check.Equal(false, NewPrograms.IsNew(known, "a", Now), "only written differently");
        Check.Equal(false, NewPrograms.IsNew(known, "c", Now.AddDays(15)), "after two weeks");
        Check.Equal(false, NewPrograms.Merge(ref known!, ["a", "c"], Now.AddDays(1)), "nothing new to save");
    }

    [Test]
    public static void Many_programs_at_once_are_not_marked()
    {
        var known = Known("a");
        NewPrograms.Merge(ref known!, Enumerable.Range(0, NewPrograms.MaxAtOnce + 1).Select(i => "p" + i), Now);
        Check.Equal(false, known.Values.Any(v => v != null));
    }

    [Test]
    public static void Dropping_puts_the_pin_where_the_line_was()
    {
        foreach (var (path, index, expected) in new[]
                 {
                     ("a", 0, "abc"), ("a", 1, "abc"), ("a", 3, "bca"), ("a", 2, "bac"), ("c", 0, "cab"), ("x", 1, "axbc"), ("x", 99, "abcx"),
                 })
        {
            var order = new List<string> { "a", "b", "c" };
            bool changed = PinList.Move(order, path, index);
            Check.Equal(expected, string.Concat(order), $"{path} to {index}");
            Check.Equal(expected != "abc", changed, $"{path} to {index} changes something");
        }
    }
}
