using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;

namespace EzShell.Core;

/// <summary>
/// Translations. The English text itself is the key, so code stays readable and a text without a translation simply
/// shows in English. One JSON file per language in Languages/ (see Languages/README.md).
/// <para>Set once at startup: texts are read when windows and lists are built, so a new choice needs a restart.</para>
/// </summary>
internal static class L
{
    /// <summary>Languages that exist, by their own name. English needs no file.</summary>
    public static readonly (string Code, string Name)[] Available =
    {
        ("en", "English"), ("de", "Deutsch"), ("es", "Español"), ("fr", "Français"),
    };

    private static Dictionary<string, string> s_texts = new();

    /// <summary>The code of the language in use.</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>The text in the current language, or the English text.</summary>
    public static string T(string english) => s_texts.TryGetValue(english, out var t) ? t : english;

    /// <summary>Same, with {0}, {1}... filled in.</summary>
    public static string F(string english, params object?[] args)
    {
        try { return string.Format(CultureInfo.CurrentCulture, T(english), args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, english, args); }
    }

    /// <param name="setting">A code from <see cref="Available"/>; empty = the language Windows is shown in.</param>
    public static void Init(string? setting)
    {
        try
        {
            Current = Pick(setting, CultureInfo.CurrentUICulture);
            s_texts = Load(Current);
        }
        catch (Exception ex)
        {
            s_texts = new();
            Current = "en";
            Log.Error("Loading the translation failed; using English", ex);
        }
    }

    internal static string Pick(string? setting, CultureInfo windows)
    {
        string code = string.IsNullOrEmpty(setting) ? windows.TwoLetterISOLanguageName : setting;
        return Available.Any(a => a.Code == code) ? code : "en";
    }

    internal static Dictionary<string, string> Load(string code)
    {
        if (code == "en") return new();
        using var s = typeof(L).Assembly.GetManifestResourceStream($"EzShell.Languages.{code}.json")
                      ?? throw new FileNotFoundException($"No translation file for '{code}'");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
    }

    /// <summary>
    /// Translates the fixed texts of a window made in XAML: everything in the logical tree that was set to a plain
    /// string. Bound texts are left alone. Call right after InitializeComponent.
    /// </summary>
    public static void Apply(DependencyObject root)
    {
        if (s_texts.Count == 0) return;
        Translate(root, Window.TitleProperty);
        Translate(root, TextBlock.TextProperty);
        Translate(root, System.Windows.Documents.Run.TextProperty);
        Translate(root, ContentControl.ContentProperty);
        Translate(root, HeaderedContentControl.HeaderProperty);
        Translate(root, HeaderedItemsControl.HeaderProperty);
        Translate(root, FrameworkElement.ToolTipProperty);
        Translate(root, AutomationProperties.NameProperty);
        Translate(root, AutomationProperties.HelpTextProperty);
        if (root is Settings.SettingRow)
        {
            Translate(root, Settings.SettingRow.TitleProperty);
            Translate(root, Settings.SettingRow.DescriptionProperty);
            Translate(root, Settings.SettingRow.MayNotWorkNoteProperty);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject d) Apply(d);
        // The row took its control's name from the English texts, and the control has only now been translated.
        (root as Settings.SettingRow)?.NameContent();
    }

    private static void Translate(DependencyObject o, DependencyProperty p)
    {
        if (o.ReadLocalValue(p) is string text && s_texts.TryGetValue(text, out var t)) o.SetCurrentValue(p, t);
    }
}

/// <summary>For texts inside control templates, which <see cref="L.Apply"/> can't reach: {core:T 'English text'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")]
    public string Text { get; } = text;
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
