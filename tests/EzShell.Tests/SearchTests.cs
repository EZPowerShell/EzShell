using System.Globalization;
using System.Text;
using EzShell.Core;
using EzShell.StartMenu;

namespace EzShell.Tests;

public static class SearchTests
{
    private static AppEntry Link(string name, string target, string args = "", string? folder = null) =>
        new(name, $@"C:\Menu\{folder}\{name}.lnk", AppKind.Shortcut, link: new LinkTarget(target, args)) { Folder = folder };

    private static AppEntry Store(string name, string id) => new(name, AppIndex.AppsFolderPrefix + id, AppKind.StoreApp);

    private static IndexSnapshot Index(params AppEntry[] apps) => new(apps.ToList(), new FolderNode("Programs"));

    private static readonly IndexSnapshot Pc = Index(
        Link("Command Prompt", @"%windir%\system32\cmd.exe"),
        Link("Developer Shell", @"C:\Windows\System32\cmd.exe", "/k dev.bat"),
        Link("7-Zip File Manager", @"C:\Program Files\7-Zip\7zFM.exe"),
        Link("Visual Studio Code", @"C:\Programs\VS Code\Code.exe"),
        Link("Word", @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE"),
        Store("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"));

    private static List<string> Find(IndexSnapshot snap, string query, int max = 20, bool settings = false) =>
        AppIndex.Search(snap, query, new RecentPrograms(), max, settings).Select(e => e.Name).ToList();

    [Test]
    public static void Programs_are_found_by_the_names_people_type()
    {
        foreach (var (query, name) in new[]
                 {
                     ("cmd", "Command Prompt"), ("cmd.exe", "Command Prompt"), ("CMD", "Command Prompt"), ("  cmd ", "Command Prompt"),
                     ("7zip", "7-Zip File Manager"), ("7 zip", "7-Zip File Manager"), ("7zfm", "7-Zip File Manager"),
                     ("vscode", "Visual Studio Code"), ("vs code", "Visual Studio Code"), ("studiocode", "Visual Studio Code"),
                     ("winword", "Word"), ("winw", "Word"), ("mspaint", "Paint"),
                 })
            Check.List(new[] { name }, Find(Pc, query), query);
    }

    [Test]
    public static void A_programs_whole_file_name_beats_similar_names()
    {
        var snap = Index(
            Link("Git CMD", @"C:\Program Files\Git\git-cmd.exe", "--cd-to-home"),
            Link("Command Prompt", @"%windir%\system32\cmd.exe"),
            Link("Windows Tools", @"%windir%\system32\control.exe", "/name Microsoft.AdministrativeTools"),
            Store("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"));
        Check.List(new[] { "Command Prompt", "Git CMD" }, Find(snap, "cmd"));
        Check.List(new[] { "Terminal", "Windows Tools" }, Find(snap, "wt"));
    }

    [Test]
    public static void Only_accents_are_ignored_not_marks_that_make_another_letter()
    {
        var snap = Index(Link("\u30D0\u30B9", @"C:\a\x.exe"), Link("Caf\u00E9", @"C:\a\y.exe")); // basu
        Check.List(new[] { "\u30D0\u30B9" }, Find(snap, "\u30D0\u30B9"));
        Check.List(Array.Empty<string>(), Find(snap, "\u30D1\u30B9")); // pasu
        Check.List(new[] { "Caf\u00E9" }, Find(snap, "cafe"));
    }

    [Test]
    public static void Text_that_only_looks_close_finds_nothing()
    {
        foreach (var query in new[] { "vcode", "zip7", "exe", "", "   ", "firefox" })
            Check.List(Array.Empty<string>(), Find(Pc, query), query);
    }

    [Test]
    public static void The_program_behind_a_shortcut_with_arguments_is_not_searched()
    {
        var snap = Index(Link("Discord", @"C:\Discord\Update.exe", "--processStart Discord.exe"),
                         Link("Some Tool", @"C:\Windows\Installer\{1234}\icon.exe"));
        Check.List(Array.Empty<string>(), Find(snap, "update"), "shared starter program");
        Check.List(Array.Empty<string>(), Find(snap, "icon"), "installer's icon file");
    }

    [Test]
    public static void Turkish_letters_i_match_whatever_is_typed()
    {
        var snap = Index(Link("İletişim", @"C:\a\x.exe"), Link("Işık Ayarları", @"C:\a\y.exe"));
        foreach (var query in new[] { "iletisim", "İLETİŞİM", "ILETISIM", "ıletışım" })
            Check.List(new[] { "İletişim" }, Find(snap, query), query);
        foreach (var query in new[] { "isik", "ışık", "IŞIK", "ayarlari" })
            Check.List(new[] { "Işık Ayarları" }, Find(snap, query), query);
    }

    [Test]
    public static void Search_is_the_same_on_a_Turkish_PC()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Check.Equal("file list", AppEntry.Fold("FILE LIST"));
            Check.List(new[] { "Visual Studio Code" }, Find(Pc, "VISUAL"));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Test]
    public static void Accents_can_be_left_out_and_typed_accents_still_match()
    {
        var snap = Index(Link("Café Éditeur", @"C:\a\x.exe"));
        foreach (var query in new[] { "cafe", "editeur", "café", "café".Normalize(NormalizationForm.FormD) })
            Check.List(new[] { "Café Éditeur" }, Find(snap, query), query);
    }

    [Test]
    public static void Japanese_names_are_found_by_their_start_and_their_middle()
    {
        var snap = Index(Link("メモ帳", @"C:\a\x.exe"), Link("ガジェット", @"C:\a\y.exe"), Link("설정", @"C:\a\z.exe"));
        Check.List(new[] { "メモ帳" }, Find(snap, "メモ"));
        Check.List(new[] { "メモ帳" }, Find(snap, "帳"));
        Check.List(new[] { "ガジェット" }, Find(snap, "ガジェ"));
        Check.List(new[] { "ガジェット" }, Find(snap, "ガジェ".Normalize(NormalizationForm.FormD)), "typed in two parts");
        Check.List(new[] { "설정" }, Find(snap, "설정"));
    }

    [Test]
    public static void Better_matches_of_an_ordinary_query_come_first()
    {
        var snap = Index(Link("OneNote", @"C:\a\onenote.exe"), Link("Sticky Notes", @"C:\a\sticky.exe"),
                         Link("Notepad++ Portable", @"C:\a\npp.exe"), Link("Notepad", @"C:\a\notepad.exe"), Link("Note", @"C:\a\n.exe"));
        // Exact, then start of the name (the shorter first), then start of a word, then anywhere.
        Check.List(new[] { "Note", "Notepad", "Notepad++ Portable", "Sticky Notes", "OneNote" }, Find(snap, "note"));
        Check.List(new[] { "Note", "Notepad" }, Find(snap, "note", max: 2), "the limit keeps the best");
    }

    [Test]
    public static void Initials_find_a_program_but_rank_below_a_matching_word()
    {
        var snap = Index(Link("Visual Studio", @"C:\a\devenv.exe"), Link("VS Installer", @"C:\a\setup.exe"));
        Check.List(new[] { "VS Installer", "Visual Studio" }, Find(snap, "vs"));
    }

    [Test]
    public static void Uninstallers_rank_below_the_programs_unless_asked_for()
    {
        var snap = Index(Link("Unity", @"C:\a\unity.exe"), Link("Uninstall Unity", @"C:\a\unins000.exe"),
                         Link("Remove Foo", @"C:\Foo\unins000.exe"));
        Check.List(new[] { "Unity", "Uninstall Unity" }, Find(snap, "unity"));
        // Its name starts with what was typed, and it still comes after a program that only has a word that does.
        var more = Index(Link("Uninstall Unity", @"C:\a\unins000.exe"), Link("Media Unpacker", @"C:\a\unpack.exe"));
        Check.List(new[] { "Media Unpacker", "Uninstall Unity" }, Find(more, "un"));
        Check.List(new[] { "Uninstall Unity" }, Find(snap, "uninstall"));
        Check.List(Array.Empty<string>(), Find(snap, "unins00"), "the file name of an uninstaller");
    }

    [Test]
    public static void Programs_used_often_move_up_but_never_past_a_much_better_match()
    {
        TestData.Fresh();
        var snap = Index(Link("Notepad", @"C:\a\notepad.exe"), Link("Notation", @"C:\a\notation.exe"),
                         Link("OneNote", @"C:\a\onenote.exe"));
        File.WriteAllText(TestData.PathOf("recent.json"), System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new RecentItem { Path = snap.Apps[1].Path, Count = 3 },
            new RecentItem { Path = snap.Apps[2].Path, Count = 1000 },
        }));
        var recents = new RecentPrograms();
        recents.Load();
        Check.List(new[] { "Notation", "Notepad", "OneNote" },
            AppIndex.Search(snap, "not", recents, 20, false).Select(e => e.Name));
    }

    [Test]
    public static void Different_programs_with_the_same_name_are_all_found_and_copies_only_once()
    {
        var snap = Index(Link("Uninstall", @"C:\A\unins000.exe", folder: "A"), Link("Uninstall", @"C:\B\unins000.exe", folder: "B"),
                         Link("Uninstall", @"C:\A\unins000.exe", folder: "A again"));
        var found = AppIndex.Search(snap, "uninstall", new RecentPrograms(), 20, false);
        Check.List(new[] { @"C:\A\unins000.exe", @"C:\B\unins000.exe" }, found.Select(e => e.Link!.Path).Order());
    }

    [Test]
    public static void Same_named_results_are_told_apart_by_their_folder_or_as_a_Store_app()
    {
        var results = new[]
        {
            Link("Spotify", @"C:\S\Spotify.exe"), Store("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            Link("Help", @"C:\x.chm", folder: "Git"), Store("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"),
            Link("Help", @"C:\y.chm", folder: "Tools"),
        };
        Check.List(new[] { "Spotify", "Spotify (Store app)", "Help (Git)", "Paint", "Help (Tools)" }, AppIndex.Labels(results));
    }

    [Test]
    public static void Settings_pages_are_found_by_name_and_by_keyword()
    {
        var none = Index();
        Check.True(Find(none, "wifi", settings: true).Contains("Wi-Fi settings"), "wifi");
        Check.Equal("Display settings", Find(none, "resolution", settings: true).FirstOrDefault());
        Check.Equal("Registry Editor", Find(none, "regedit", settings: true).FirstOrDefault());
    }

    [Test]
    public static void A_settings_page_is_not_hidden_by_a_program_of_the_same_name()
    {
        var programs = new[] { Link("Storage", @"C:\a\s.exe"), Link("Services", @"C:\Windows\system32\services.msc") };
        var page = new AppEntry("Storage", "ms-settings:storagesense", AppKind.Setting);
        var tool = new AppEntry("services", "services.msc", AppKind.Setting);
        Check.Equal(false, AppIndex.IsListedAsProgram(page, programs));
        Check.Equal(true, AppIndex.IsListedAsProgram(tool, programs));
        var translated = new AppEntry("Dienste", "services.msc", AppKind.Setting) { EnglishName = "Services" };
        Check.Equal(true, AppIndex.IsListedAsProgram(translated, programs), "EzShell in German on an English Windows");
    }

    [Test]
    public static void The_program_name_is_the_file_name_without_its_extension()
    {
        Check.Equal("winword", AppEntry.ProgramName(@"C:\Office\WINWORD.EXE", ""));
        Check.Equal("devmgmt", AppEntry.ProgramName("devmgmt.msc", null));
        foreach (var (path, args) in new[]
                 {
                     ((string?)null, ""), ("", ""), (@"C:\a\manual.pdf", ""), (@"C:\a\app.exe", "--x"),
                     (@"C:\Windows\Installer\{1234}\app.exe", ""),
                 })
            Check.True(AppEntry.ProgramName(path, args) == null, $"a name for '{path}' '{args}'");
        Check.Equal("7zip", AppEntry.Compact("7-zip"));
        Check.Equal("7zip", AppEntry.Compact("7 zip!"));
    }

    [Test]
    public static void Very_long_searches_do_not_hang_or_match_by_accident()
    {
        string[] words = Enumerable.Repeat("aaaaaaaa", 12).ToArray();
        Check.Equal(false, AppIndex.MatchesAcrossWords(words, new string('a', 60) + "b"));
        Check.Equal(true, AppIndex.MatchesAcrossWords(words, new string('a', 63)));
    }

    [Test]
    public static void A_Store_app_has_a_readable_name_before_the_index_is_there()
    {
        foreach (var (id, name) in new[]
                 {
                     ("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "WindowsTerminal"),
                     ("5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", "WhatsAppDesktop"),
                     (@"{6D809377-6AF0-444B-8957-A3773F02200E}\7-Zip\7zFM.exe", "7zFM"),
                     ("Microsoft.AutoGenerated.{BB044BFD-25B7-2FAA-22A8-6371A93E0456}", "Program"),
                     ("Microsoft.Office.WINWORD.EXE.15", "WINWORD"), ("MSEdge", "MSEdge"), ("com.squirrel.Discord.Discord", "Discord"),
                 })
            Check.Equal(name, AppIndex.NameFromAppId(AppIndex.AppsFolderPrefix + id), id);
    }

    [Test]
    public static void Store_apps_are_added_unless_a_shortcut_already_is_that_program()
    {
        var apps = new List<AppEntry>
        {
            Link("Spotify", @"C:\Users\u\Spotify\Spotify.exe"),
            Link("Notepad", @"%windir%\notepad.exe"),
            Link("YouTube", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge_proxy.exe", "--app-id=x"),
            Link("7-Zip", @"C:\Program Files\7-Zip\7zFM.exe"),
        };
        var added = AppIndex.AddMissingFrom(new[]
        {
            Store("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"), // a second, different program
            Store("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),   // Windows' shortcut opens this one
            Store("YouTube", "www.youtube.com-54E21B02_pd8mbgmqs65xy!App"),   // the same website app
            Store("7-Zip", @"{6D809377-6AF0-444B-8957-A3773F02200E}\7-Zip\7zFM.exe"),
            Store("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"),
        }, apps, @"C:\Windows");
        Check.List(new[] { "Spotify", "Paint" }, added.Select(a => a.Name));
        Check.Equal(6, apps.Count);
    }

    [Test]
    public static void A_shortcut_gets_the_id_of_its_recent_files_only_when_the_name_is_unique()
    {
        AppEntry Listed(string name, string id) => new(name, AppIndex.AppsFolderPrefix + id, AppKind.StoreApp) { AppId = id };
        var word = Link("Word", @"C:\Office\WINWORD.EXE");
        var uninstall = Link("Uninstall", @"C:\a\unins000.exe");
        var twice = Link("Tool", @"C:\a\tool.exe");
        var added = AppIndex.AddMissingFrom(new[]
        {
            Listed("Word", "Microsoft.Office.WINWORD.EXE.15"), Listed("Uninstall", "a"), Listed("Uninstall", "b"), Listed("Tool", "c"),
        }, [word, uninstall, twice, Link("Tool", @"C:\b\tool.exe", folder: "B")], @"C:\Windows");
        Check.Equal(0, added.Count);
        Check.Equal("Microsoft.Office.WINWORD.EXE.15", word.AppId);
        Check.True(uninstall.AppId == null && twice.AppId == null, "a guessed id would show another program's files");
    }

    [Test]
    public static void Recent_files_open_in_the_program_a_shortcut_really_starts()
    {
        Check.Equal(@"C:\Office\WINWORD.EXE", RecentFiles.ProgramFor(Link("Word", @"C:\Office\WINWORD.EXE")));
        Check.True(RecentFiles.ProgramFor(Link("Discord", @"C:\d\Update.exe", "--processStart Discord.exe")) == null, "a launcher");
        Check.True(RecentFiles.ProgramFor(Store("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App")) == null, "a Store app");
    }

    // ---- Commands and files ----

    [Test]
    public static void A_command_is_split_into_program_and_arguments()
    {
        foreach (var (text, name, args) in new[]
                 {
                     ("ping 1.1.1.1", "ping", "1.1.1.1"), ("  cmd  ", "cmd", ""), ("\"unfinished", "unfinished", ""),
                     (@"""C:\Program Files\a.exe"" -x y", @"C:\Program Files\a.exe", "-x y"),
                 })
            Check.Equal((name, args), CommandResolver.Split(text), text);
    }

    [Test]
    public static void Arguments_are_told_apart_from_more_search_words()
    {
        foreach (var args in new[] { "/s /t 0", "1.1.1.1", "example.com", "-a", "%temp%" })
            Check.Equal(true, CommandResolver.LooksLikeArguments(args), args);
        foreach (var args in new[] { "my tax letter", "" }) // "find my tax letter" is a search, not find.exe
            Check.Equal(false, CommandResolver.LooksLikeArguments(args), args);
    }

    [Test]
    public static void Paths_are_recognized()
    {
        foreach (var path in new[] { @"C:\", "d:", "d:/x", @"\\server\share", @"\\s" }) Check.Equal(true, CommandResolver.IsPath(path), path);
        foreach (var text in new[] { @"\\", @"\\\", "note: buy milk", "word", "a:b", "" }) Check.Equal(false, CommandResolver.IsPath(text), text);
    }

    [Test]
    public static void On_a_server_a_program_with_arguments_is_told_from_a_path()
    {
        foreach (var (text, path, args) in new (string, string, string?)[]
                 {
                     ("\"\\\\nas\\my tools\\setup.exe\" /S", @"\\nas\my tools\setup.exe", "/S"),
                     (@"\\nas\tools\setup.exe /S", @"\\nas\tools\setup.exe", "/S"),
                     (@"\\nas\my tools\setup.exe", @"\\nas\my tools\setup.exe", null),
                     (@"\\nas\my files", @"\\nas\my files", null),
                 })
        {
            var match = CommandResolver.Resolve(text);
            Check.Equal((path, args), (match?.Entry.Path, match?.Entry.Arguments), text);
            Check.Equal(true, match!.GoesFirst(text, []), text);
        }
    }

    [Test]
    public static void Only_programs_can_be_run_as_administrator()
    {
        foreach (var (text, can) in new[] { ("https://example.com", false), ("mailto:a@example.com", false), (@"\\nas\a.exe", true), (@"\\nas\docs", false) })
            Check.Equal(can, CommandResolver.Resolve(text)!.Entry.CanRunAsAdmin, text);
        Check.Equal(true, Command("winword", "winword.exe").Entry.CanRunAsAdmin, "by name");
    }

    private static CommandMatch Command(string text, string file, string? args = null) =>
        new(new AppEntry("Run " + text, file, AppKind.Command, args), CommandResolver.LooksLikeArguments(args ?? ""), file);

    [Test]
    public static void A_command_only_goes_above_results_nobody_could_mean()
    {
        var help = Command("help", @"C:\Windows\System32\help.exe");
        Check.Equal(false, help.GoesFirst("help", [Store("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App")]), "Get Help");
        Check.Equal(false, help.GoesFirst("help.exe", [Store("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App")]), "help.exe with Get Help");
        Check.Equal(true, help.GoesFirst("help", [Link("Whelper", @"C:\x\w.exe")]), "only inside a word");
        Check.Equal(true, Command("ping", @"C:\Windows\System32\PING.EXE").GoesFirst("ping", []), "nothing else found");
        Check.Equal(false, Command("find my letter", @"C:\Windows\System32\find.exe", "my letter").GoesFirst("find my letter", []), "a search");
        Check.Equal(true, Command("ping 1.1.1.1", @"C:\Windows\System32\PING.EXE", "1.1.1.1").GoesFirst("ping 1.1.1.1", []), "with an address");
        Check.Equal(false, Command("powershell 7", @"C:\x\powershell.exe", "7").GoesFirst("powershell 7", [Link("PowerShell 7 (x64)", @"C:\y\pwsh.exe")]), "a program with that name");
    }

    [Test]
    public static void A_command_does_not_repeat_the_program_that_was_found()
    {
        var cmd = Command("cmd", @"C:\Windows\System32\cmd.exe");
        Check.Equal(true, cmd.Repeats(Link("Command Prompt", @"%windir%\system32\cmd.exe")), "same program");
        Check.Equal(false, cmd.Repeats(Link("Developer Shell", @"%windir%\system32\cmd.exe", "/k dev.bat")), "started differently");
        Check.Equal(true, Command("notepad", @"C:\Windows\notepad.exe").Repeats(Store("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App")), "same name");
        Check.Equal(false, Command("cmd /c dir", @"C:\Windows\System32\cmd.exe", "/c dir").Repeats(Link("Command Prompt", @"%windir%\system32\cmd.exe")), "arguments");
    }

    [Test]
    public static void Typed_quotes_and_symbols_cannot_change_the_index_query()
    {
        string sql = FileSearch.BuildQuery("tax' OR \"1\"=\"1*", FileSearch.NameColumn)!;
        Check.True(sql.Contains("CONTAINS(System.FileName, '\"tax*\" AND \"OR*\" AND \"1*\" AND \"1*\"')"), sql);
        Check.True(FileSearch.BuildQuery(" '\"*-- ", FileSearch.NameColumn) == null, "symbols alone search nothing");
        Check.List(["r\u00e9sum\u00e9", "\u65e5\u672c\u8a9e", "2024"], FileSearch.Words("r\u00e9sum\u00e9, \u65e5\u672c\u8a9e-2024"));
    }

    [Test]
    public static void Index_addresses_become_paths()
    {
        foreach (var (url, path) in new[]
                 {
                     ("file:C:/Users/me/a b.txt", @"C:\Users\me\a b.txt"), ("file:///C:/a.txt", @"C:\a.txt"),
                     ("file://server/share/a.txt", @"\\server\share\a.txt"), ("mapi://x/y", null),
                 })
            Check.Equal(path, FileSearch.PathFromUrl(url), url);
    }

    [Test]
    public static void Found_files_stay_only_while_they_match_what_is_typed()
    {
        var files = new[] { "R\u00e9sum\u00e9 2024.docx", "Taxes 2024.xlsx" }.Select(n => new AppEntry(n, @"C:\" + n, AppKind.File)).ToList();
        Check.Equal(2, FileSearch.StillMatching(files, "2024").Count);
        Check.List(["R\u00e9sum\u00e9 2024.docx"], FileSearch.StillMatching(files, "2024 resum").Select(e => e.Name));
    }
}
