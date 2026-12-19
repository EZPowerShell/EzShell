using System.Windows;
using System.Windows.Controls;

namespace EzShell.Settings;

/// <summary>
/// A settings "card": title + description on the left, the control (Content) on the right.
/// Optional badges: "Explorer restart" (<see cref="NeedsRestart"/>) and a "may not work on every Windows
/// version" note (<see cref="MayNotWork"/>). <see cref="IsHighlighted"/> marks the row a search jumped to.
/// </summary>
public class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingRow),
            new PropertyMetadata("", (d, e) =>
                ((SettingRow)d).DescriptionVisibility = string.IsNullOrEmpty(e.NewValue as string) ? Visibility.Collapsed : Visibility.Visible));

    public static readonly DependencyProperty DescriptionVisibilityProperty =
        DependencyProperty.Register(nameof(DescriptionVisibility), typeof(Visibility), typeof(SettingRow),
            new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty NeedsRestartProperty =
        DependencyProperty.Register(nameof(NeedsRestart), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    public static readonly DependencyProperty MayNotWorkProperty =
        DependencyProperty.Register(nameof(MayNotWork), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    public static readonly DependencyProperty IsHighlightedProperty =
        DependencyProperty.Register(nameof(IsHighlighted), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        NameContent();
    }

    /// <summary>Toggles have no label of their own; give the hosted control the row title for screen readers.</summary>
    private void NameContent()
    {
        if (Content is DependencyObject d && !string.IsNullOrEmpty(Title)
            && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(d)))
            System.Windows.Automation.AutomationProperties.SetName(d, Title);
        if (Content is DependencyObject h && !string.IsNullOrEmpty(Description)
            && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetHelpText(h)))
            System.Windows.Automation.AutomationProperties.SetHelpText(h, Description);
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
    public bool IsHighlighted { get => (bool)GetValue(IsHighlightedProperty); set => SetValue(IsHighlightedProperty, value); }
}
