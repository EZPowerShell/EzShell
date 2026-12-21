using EzShell.StartMenu;

namespace EzShell.Tests;

public class MenuStateTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void First_list_of_programs_is_not_new()
    {
        Dictionary<string, DateTime?>? known = null;
        Assert.True(NewPrograms.Merge(ref known, new[] { "a", "b" }, Now));
        Assert.All(known!.Values, v => Assert.Null(v));
    }

    [Fact]
    public void A_program_added_later_is_new_once()
    {
        Dictionary<string, DateTime?>? known = null;
        NewPrograms.Merge(ref known, new[] { "a" }, Now);
        Assert.True(NewPrograms.Merge(ref known, new[] { "A", "b" }, Now));
        Assert.Equal(Now, known!["b"]);
        Assert.Null(known["a"]);
        Assert.False(NewPrograms.Merge(ref known, new[] { "a", "b" }, Now.AddDays(1)));
    }

    [Fact]
    public void A_flood_of_programs_is_not_marked()
    {
        Dictionary<string, DateTime?>? known = null;
        NewPrograms.Merge(ref known, new[] { "a" }, Now);
        NewPrograms.Merge(ref known, Enumerable.Range(0, NewPrograms.MaxAtOnce + 1).Select(i => "p" + i), Now);
        Assert.All(known!.Values, v => Assert.Null(v));
    }

    [Theory]
    [InlineData("a", 0, "abc")]
    [InlineData("a", 1, "abc")] // dropped right after itself
    [InlineData("a", 3, "bca")]
    [InlineData("a", 2, "bac")]
    [InlineData("c", 0, "cab")]
    [InlineData("x", 1, "axbc")]
    [InlineData("x", 99, "abcx")]
    public void Dropping_puts_the_pin_where_the_line_was(string path, int index, string expected)
    {
        var order = new List<string> { "a", "b", "c" };
        PinList.Move(order, path, index);
        Assert.Equal(expected, string.Concat(order));
    }

    [Fact]
    public void Environment_block_skips_hidden_drive_entries()
    {
        var env = EnvironmentRefresh.Parse(new[] { @"=C:=C:\Users", "Path=a;b=c", "EMPTY=" });
        Assert.Equal(new Dictionary<string, string> { ["Path"] = "a;b=c", ["EMPTY"] = "" }, env);
    }
}
