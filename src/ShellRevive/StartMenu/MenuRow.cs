using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShellRevive.StartMenu;

/// <summary>
/// One clickable line in the menu: optional icon, text, optional chevron. Hover and keyboard
/// selection share a single highlight managed by the owning window.
/// </summary>
internal sealed class MenuRow : Border
{
    public const string GlyphFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public const string ChevronRight = "";
    public const string ChevronDown = "";
    public const string ChevronLeft = "";

    private readonly MenuTheme _theme;
    private readonly Action<MenuRow?> _select;
    private readonly TextBlock? _chevron;
    private bool _pressed;
    private bool _selected;

    public MenuRow(MenuTheme theme, Action<MenuRow?> select, string text, int iconSize,
                   string? chevron = null, bool bold = false, double fontSize = 13, Thickness? padding = null)
    {
        _theme = theme;
        _select = select;
        Background = Brushes.Transparent;
        CornerRadius = new CornerRadius(4);
        Margin = new Thickness(6, 1, 6, 1);
        Padding = padding ?? (iconSize >= 32 ? new Thickness(6, 4, 8, 4) : new Thickness(8, 5, 8, 5));
        SnapsToDevicePixels = true;
        Focusable = false;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (iconSize > 0)
        {
            Icon = new Image
            {
                Width = iconSize,
                Height = iconSize,
                Margin = new Thickness(0, 0, iconSize >= 32 ? 10 : 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Stretch = Stretch.Uniform,
            };
            RenderOptions.SetBitmapScalingMode(Icon, BitmapScalingMode.HighQuality);
            grid.Children.Add(Icon);
        }

        Label = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = theme.Foreground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(Label, 1);
        grid.Children.Add(Label);

        if (chevron != null)
        {
            _chevron = new TextBlock
            {
                Text = chevron,
                FontFamily = new FontFamily(GlyphFont),
                FontSize = 10,
                Foreground = theme.SecondaryForeground,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(_chevron, 2);
            grid.Children.Add(_chevron);
        }

        Child = grid;
        ToolTipService.SetInitialShowDelay(this, 900);
    }

    public Image? Icon { get; }
    public TextBlock Label { get; }

    /// <summary>Runs on click / Enter.</summary>
    public Action? Invoked { get; set; }
    /// <summary>Builds the right-click menu (null = none).</summary>
    public Func<ContextMenu?>? ContextMenuFactory { get; set; }
    /// <summary>Optional payload (AppEntry, folder state...).</summary>
    public object? Payload { get; set; }
    /// <summary>Indentation level in the All Programs tree.</summary>
    public int Depth { get; set; }
    /// <summary>Called when the mouse rests on the row (used for hover-opened submenus).</summary>
    public Action? Hovered { get; set; }
    public Action? HoverEnded { get; set; }

    public void SetChevron(string glyph)
    {
        if (_chevron != null) _chevron.Text = glyph;
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            Background = value ? _theme.Hover : Brushes.Transparent;
        }
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _select(this);
        Hovered?.Invoke();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pressed = false;
        if (_selected) _select(null);
        HoverEnded?.Invoke();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = true;
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_pressed) return;
        _pressed = false;
        e.Handled = true;
        Invoked?.Invoke();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        ShowContextMenu();
    }

    public void ShowContextMenu()
    {
        var menu = ContextMenuFactory?.Invoke();
        if (menu == null) return;
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
}
