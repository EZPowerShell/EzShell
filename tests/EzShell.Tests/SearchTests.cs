using EzShell.StartMenu;

namespace EzShell.Tests;

public class SearchTests
{
    [Theory]
    [InlineData("ping 1.1.1.1", "ping", "1.1.1.1")]
    [InlineData("\"C:\\Program Files\\a.exe\" -x y", "C:\\Program Files\\a.exe", "-x y")]
    [InlineData("  cmd  ", "cmd", "")]
    [InlineData("\"unfinished", "unfinished", "")]
    public void Splits_a_command(string text, string name, string args)
        => Assert.Equal((name, args), CommandResolver.Split(text));

    [Theory]
    [InlineData("/s /t 0", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("example.com", true)]
    [InlineData("my tax letter", false)] // "find my tax letter" is a search, not find.exe
    [InlineData("", false)]
    public void Tells_arguments_from_a_search(string args, bool expected)
        => Assert.Equal(expected, CommandResolver.LooksLikeArguments(args));

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData("d:", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\", false)]
    [InlineData("note: buy milk", false)]
    [InlineData("word", false)]
    public void Recognizes_paths(string text, bool expected) => Assert.Equal(expected, CommandResolver.IsPath(text));

    [Fact]
    public void Typed_quotes_and_symbols_cannot_change_the_index_query()
    {
        string sql = FileSearch.BuildQuery("tax' OR \"1\"=\"1*", "System.FileName")!;
        Assert.Contains("CONTAINS(System.FileName, '\"tax*\" AND \"OR*\" AND \"1*\" AND \"1*\"')", sql);
    }

    [Fact]
    public void Symbols_alone_search_nothing() => Assert.Null(FileSearch.BuildQuery(" '\"*-- ", "System.FileName"));

    [Fact]
    public void Words_keep_other_scripts() => Assert.Equal(new[] { "résumé", "日本語", "2024" }, FileSearch.Words("résumé, 日本語-2024"));

    [Theory]
    [InlineData("file:C:/Users/me/a b.txt", @"C:\Users\me\a b.txt")]
    [InlineData("file:///C:/a.txt", @"C:\a.txt")]
    [InlineData("file://server/share/a.txt", @"\\server\share\a.txt")]
    [InlineData("mapi://x/y", null)]
    public void Converts_index_addresses(string url, string? path) => Assert.Equal(path, FileSearch.PathFromUrl(url));

    [Theory]
    [InlineData(@"C:\Program Files\Office\WINWORD.EXE", "winword")]
    [InlineData(@"C:\Windows\System32\rundll32.exe", null)]
    [InlineData(@"C:\App\unins000.exe", null)]
    [InlineData(@"C:\Docs\readme.txt", null)]
    [InlineData(null, null)]
    public void Exe_name_becomes_a_keyword(string? target, string? expected) => Assert.Equal(expected, ShortcutReader.ExeKeyword(target));

    private static AppEntry App(string name, string path, string? target = null) => new(name, path, AppKind.Shortcut)
    { TargetExe = target, Keywords = ShortcutReader.ExeKeyword(target) is { } k ? new[] { k } : Array.Empty<string>() };

    private static List<string> Find(string text, params AppEntry[] apps) =>
        AppIndex.Search(new IndexSnapshot(apps.ToList(), new FolderNode("Programs")), text, new RecentPrograms(), 10, settings: false)
                .Select(a => a.Path).ToList();

    [Fact]
    public void Finds_a_program_by_its_exe_name_and_prefers_the_plain_one()
        => Assert.Equal(new[] { "cp", "node" }, Find("cmd",
            App("Node.js command prompt", "node", @"C:\Windows\System32\cmd.exe"),
            App("Command Prompt", "cp", @"C:\Windows\System32\cmd.exe"),
            App("Paint", "paint", @"C:\p.exe")));

    [Fact]
    public void Different_programs_with_one_name_are_both_found()
        => Assert.Equal(2, Find("spotify", App("Spotify", "a", @"C:\1\Spotify.exe"), App("Spotify", "b", @"C:\2\Spotify.exe")).Count);

    [Fact]
    public void Two_shortcuts_to_one_program_are_found_once()
        => Assert.Single(Find("spotify", App("Spotify", "a", @"C:\1\Spotify.exe"), App("Spotify", "b", @"C:\1\Spotify.exe")));
}
