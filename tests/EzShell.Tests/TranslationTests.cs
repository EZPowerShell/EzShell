using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using EzShell.Core;

namespace EzShell.Tests;

public class TranslationTests
{
    public static TheoryData<string> Languages => new(L.Available.Select(a => a.Code).Where(c => c != "en"));

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_translation_belongs_to_a_text_in_the_app(string code)
    {
        var used = TextsInSource();
        Assert.True(used.Count > 300, "The texts in the source were not found");
        var unknown = L.Load(code).Keys.Where(k => !used.Contains(k)).ToList();
        Assert.True(unknown.Count == 0, $"{code}.json translates texts that are no longer in the app:\n" + string.Join("\n", unknown));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Placeholders_and_line_breaks_match(string code)
    {
        static string Shape(string s) => string.Join(' ', Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().Order())
                                         + " " + s.Count(c => c == '\n');
        var wrong = L.Load(code).Where(t => string.IsNullOrWhiteSpace(t.Value) || Shape(t.Key) != Shape(t.Value)).Select(t => t.Key).ToList();
        Assert.True(wrong.Count == 0, $"{code}.json has a different {{0}} or \\n than the English in:\n" + string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "ja-JP", "en")]
    [InlineData("fr", "de-DE", "fr")]
    [InlineData("xx", "de-DE", "en")]
    public void Picks_the_language(string setting, string windows, string expected) =>
        Assert.Equal(expected, L.Pick(setting, CultureInfo.GetCultureInfo(windows)));

    /// <summary>Every text the app can show: L.T and L.F in code, the Settings search entries, and the settings window.</summary>
    private static HashSet<string> TextsInSource([CallerFilePath] string here = "")
    {
        string src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "EzShell"));
        var texts = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, file);
            if (rel.StartsWith("obj") || rel.StartsWith("bin")) continue;
            string code = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(code, "\\bL\\.[TF]\\(\"((?:[^\"\\\\]|\\\\.)*)\"")) texts.Add(Regex.Unescape(m.Groups[1].Value));
            if (Path.GetFileName(file) == "AppIndex.cs")
                foreach (Match m in Regex.Matches(code, "^\\s+[SC]\\(\"([^\"]+)\"", RegexOptions.Multiline)) texts.Add(m.Groups[1].Value);
        }
        string xaml = File.ReadAllText(Path.Combine(src, "Settings", "SettingsWindow.xaml"));
        foreach (Match m in Regex.Matches(xaml, "\"([^\"]*)\""))
        {
            string value = WebUtility.HtmlDecode(m.Groups[1].Value);
            var inTemplate = Regex.Match(value, @"^\{core:T (['""])(.*)\1\}$");
            texts.Add(inTemplate.Success ? inTemplate.Groups[2].Value : value);
        }
        return texts;
    }
}
