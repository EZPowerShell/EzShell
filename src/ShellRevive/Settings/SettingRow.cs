using System.Windows;
using System.Windows.Controls;

namespace ShellRevive.Settings;

/// <summary>A settings "card": title + description on the left, the control (Content) on the right.</summary>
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
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public Visibility DescriptionVisibility
    {
        get => (Visibility)GetValue(DescriptionVisibilityProperty);
        set => SetValue(DescriptionVisibilityProperty, value);
    }
}
