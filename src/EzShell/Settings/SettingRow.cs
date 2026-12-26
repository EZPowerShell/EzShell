using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using EzShell.Core;

namespace EzShell.Settings;

/// <summary>
/// A settings "card": title + description on the left, the control (Content) on the right.
/// Optional badges: "Explorer restart" (<see cref="NeedsRestart"/>) and a "may not work on every Windows
/// version" note (<see cref="MayNotWork"/>). <see cref="IsHighlighted"/> marks the row a search jumped to.
/// </summary>
public class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(SettingRow),
            new PropertyMetadata("", (d, _) => ((SettingRow)d).NameContent()));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingRow),
            new PropertyMetadata("", (d, e) =>
            {
                var row = (SettingRow)d;
                row.DescriptionVisibility = string.IsNullOrEmpty(e.NewValue as string) ? Visibility.Collapsed : Visibility.Visible;
                row.NameContent();
                // A row marked as live (the update status) reports what is going on.
                if (row.IsVisible && AutomationProperties.GetLiveSetting(row) != AutomationLiveSetting.Off)
                    ScreenReader.Say(Window.GetWindow(row), e.NewValue as string, row.Title);
            }));

    public static readonly DependencyProperty DescriptionVisibilityProperty =
        DependencyProperty.Register(nameof(DescriptionVisibility), typeof(Visibility), typeof(SettingRow),
            new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty NeedsRestartProperty =
        DependencyProperty.Register(nameof(NeedsRestart), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    public static readonly DependencyProperty MayNotWorkProperty =
        DependencyProperty.Register(nameof(MayNotWork), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    public static readonly DependencyProperty MayNotWorkNoteProperty =
        DependencyProperty.Register(nameof(MayNotWorkNote), typeof(string), typeof(SettingRow),
            new PropertyMetadata(L.T("Might not work on every version of Windows.")));

    public static readonly DependencyProperty IsHighlightedProperty =
        DependencyProperty.Register(nameof(IsHighlighted), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    /// <summary>
    /// A drop-down with long choices (some translations of "Which versions to get") would take the whole row and leave
    /// the text a word or two per line. Cap it at a bit over half the row; its own text is then trimmed, and the open
    /// list still shows every choice in full.
    /// </summary>
    protected override Size MeasureOverride(Size constraint)
    {
        if (Content is ComboBox box && !double.IsInfinity(constraint.Width))
            box.MaxWidth = constraint.Width * 0.55;
        return base.MeasureOverride(constraint);
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        _givenName = _givenHelp = "";
        NameContent();
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        NameContent(); // XAML hands over the control before it has set anything on it, such as a button's text
    }

    private string _givenName = "", _givenHelp = "";

    /// <summary>
    /// Toggles have no label of their own; give the hosted control the row title for screen readers, and the
    /// description as its help text. Names the page sets itself are left alone.
    /// </summary>
    internal void NameContent()
    {
        if (Content is not DependencyObject control) return;
        // A button is known by its own text, which can change ("Check now", "Install 1.2"). It only takes the title
        // when that says more ("Open" in "Open Windows taskbar settings"); otherwise the title comes with the help.
        bool ownName = control is Button { Content: string text } && !Title.Contains(text.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
        string name = ownName ? "" : Title;
        string help = ownName ? $"{Title}. {Description}".TrimEnd() : Description;
        if (NeedsRestart) help = $"{help} {L.T("Takes effect after Explorer restarts.")}".TrimStart();
        if (AutomationProperties.GetName(control) == _givenName) AutomationProperties.SetName(control, _givenName = name);
        if (AutomationProperties.GetHelpText(control) == _givenHelp) AutomationProperties.SetHelpText(control, _givenHelp = help);
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public Visibility DescriptionVisibility
    {
        get => (Visibility)GetValue(DescriptionVisibilityProperty);
        set => SetValue(DescriptionVisibilityProperty, value);
    }
    /// <summary>The change only shows after Explorer restarts.</summary>
    public bool NeedsRestart { get => (bool)GetValue(NeedsRestartProperty); set => SetValue(NeedsRestartProperty, value); }
    /// <summary>Windows may block or ignore this on some builds.</summary>
    public bool MayNotWork { get => (bool)GetValue(MayNotWorkProperty); set => SetValue(MayNotWorkProperty, value); }
    /// <summary>What the note says, when there's more to tell than the default.</summary>
    public string MayNotWorkNote { get => (string)GetValue(MayNotWorkNoteProperty); set => SetValue(MayNotWorkNoteProperty, value); }
    public bool IsHighlighted { get => (bool)GetValue(IsHighlightedProperty); set => SetValue(IsHighlightedProperty, value); }
}
