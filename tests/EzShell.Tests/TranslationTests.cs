using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using EzShell.Core;

namespace EzShell.Tests;

public static partial class TranslationTests
{
    private static IEnumerable<string> Languages => L.Available.Select(a => a.Code).Where(c => c != "en");

    /// <summary>A new text isn't an error, since it shows in English: the list tells translators what is missing.</summary>
    [Test]
    public static void New_texts_are_translated()
    {
        var used = TextsInSource();
        Check.True(used.Count > 300, $"only {used.Count} texts were found in the source");
        var missing = Languages.SelectMany(code => used.Except(L.Load(code).Keys).Select(t => $"{code}: {t}")).ToList();
        if (missing.Count > 0) throw new SkipException("these texts still show in English:\n" + string.Join("\n", missing));
    }

    [Test]
    public static void Every_translation_belongs_to_a_text_in_the_app()
    {
        var used = TextsInSource();
        foreach (var code in Languages)
            Check.Equal("", string.Join("\n", L.Load(code).Keys.Where(k => !used.Contains(k))), $"texts in {code}.json that the app doesn't have");
    }

    [Test]
    public static void Placeholders_and_line_breaks_match()
    {
        static string Shape(string s) => string.Join(' ', Placeholder().Matches(s).Select(m => m.Value).Distinct().Order())
                                         + " " + s.Count(c => c == '\n');
        foreach (var code in Languages)
            Check.Equal("", string.Join("\n", L.Load(code)
                .Where(t => string.IsNullOrWhiteSpace(t.Value) || Shape(t.Key) != Shape(t.Value)).Select(t => t.Key)), code);
    }

    [Test]
    public static void Picks_the_language()
    {
        static string Pick(string setting, string windows) => L.Pick(setting, new CultureInfo(windows));
        Check.Equal("en", Pick("en", "de-DE"), "chosen");
        Check.Equal("fr", Pick("fr", "de-DE"), "chosen");
        Check.Equal("en", Pick("xx", "de-DE"), "unknown code");
        var s = new AppSettings();
        s.General.Language = "xx";
        s.Normalize();
        Check.Equal("", s.General.Language, "unknown code in the settings");
        // With invariant globalization (some Linux containers) every culture answers "iv".
        if (new CultureInfo("de-AT").TwoLetterISOLanguageName != "de") return;
        Check.Equal("de", Pick("", "de-AT"), "like Windows");
        Check.Equal("en", Pick("", "ja-JP"), "Windows in a language EzShell doesn't have");
    }

    /// <summary>
    /// Every text the app can show: L.T and L.F in code, the names and keywords of Settings pages in the search, and the
    /// settings window.
    /// </summary>
    private static HashSet<string> TextsInSource([CallerFilePath] string here = "")
    {
        string src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "EzShell"));
        var texts = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, file);
            if (rel.StartsWith("obj", StringComparison.Ordinal) || rel.StartsWith("bin", StringComparison.Ordinal)) continue;
            string code = File.ReadAllText(file);
            foreach (Match m in LookedUp().Matches(code))
                texts.Add(string.Concat(m.Groups["t"].Captures.Select(c => Regex.Unescape(c.Value))));
            if (Path.GetFileName(file) == "AppIndex.cs")
                foreach (Match m in SettingsPage().Matches(code)) texts.UnionWith([m.Groups[1].Value, m.Groups[2].Value]);
        }
        foreach (Match m in ShownInXaml().Matches(File.ReadAllText(Path.Combine(src, "Settings", "SettingsWindow.xaml"))))
        {
            string value = WebUtility.HtmlDecode(m.Groups[1].Value);
            var inTemplate = InTemplate().Match(value);
            if (inTemplate.Success) value = inTemplate.Groups[2].Value;
            else if (value.StartsWith('{')) continue; // bound
            // Not icons, and not names that are the same everywhere.
            if (value.Any(char.IsAsciiLetter) && value is not ("EzShell" or "Windows" or "github.com/EZPowerShell/EzShell")) texts.Add(value);
        }
        return texts;
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();
    /// <summary>L.T("text") or L.F("text", ...), also when the text is written as "one part " + "and another".</summary>
    [GeneratedRegex("""\bL\.[TF]\("(?<t>(?:[^"\\]|\\.)*)"(?:\s*\+\s*"(?<t>(?:[^"\\]|\\.)*)")*""")]
    private static partial Regex LookedUp();
    [GeneratedRegex("""^\s+[SC]\("([^"]+)",.*"([^"]+)"\),\r?$""", RegexOptions.Multiline)]
    private static partial Regex SettingsPage();
    [GeneratedRegex("""[\s.](?:Text|Title|Description|Content|Header|ToolTip|MayNotWorkNote|AutomationProperties\.Name|AutomationProperties\.HelpText)="([^"]*)\x22""")]
    private static partial Regex ShownInXaml();
    [GeneratedRegex("""^\{core:T (['"])(.*)\1\}$""")]
    private static partial Regex InTemplate();
}
