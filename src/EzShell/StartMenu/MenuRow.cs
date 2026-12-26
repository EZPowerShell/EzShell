using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EzShell.Core;

namespace EzShell.StartMenu;

/// <summary>
/// One clickable line in the menu: optional icon, text, optional chevron. Hover and keyboard
/// selection share a single highlight managed by the owning window.
/// </summary>
internal sealed class MenuRow : Border
{
    public const string GlyphFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    /// <summary>Shared (one per process instead of one per row).</summary>
    public static readonly FontFamily GlyphFontFamily = new(GlyphFont);
    public static readonly FontFamily TextFontFamily = new("Segoe UI Variable Text, Segoe UI");
    public const string ChevronRight = "";
    public const string ChevronDown = "";
    public const string ChevronLeft = "";

    /// <summary>Part of the row's size: a row that sets its own Padding has this much less to give.</summary>
    public const double OutlineWidth = 1;

    private readonly MenuTheme _theme;
    private readonly Action<MenuRow?> _select;
    private readonly TextBlock? _chevron;
    private bool _pressed;
    private bool _selected;

    public MenuRow(MenuTheme theme, Action<MenuRow?> select, string text, int iconSize,
                   string? chevron = null, bool bold = false, double fontSize = 0, Thickness? padding = null)
    {
        _theme = theme;
        _select = select;
        var metrics = theme.Metrics;
        if (fontSize <= 0) fontSize = metrics.FontSize;
        Background = Brushes.Transparent;
        BorderBrush = Brushes.Transparent; // the outline of the highlight; always there, so rows don't shift
        BorderThickness = new Thickness(OutlineWidth);
        CornerRadius = new CornerRadius(4);
        Margin = new Thickness(6, 1, 6, 1);
        // Row height follows the menu Size setting through the vertical padding.
        var pad = padding ?? (iconSize >= metrics.BigIcon ? new Thickness(6, 4, 8, 4) : new Thickness(8, 5, 8, 5));
        Padding = new Thickness(Math.Max(0, pad.Left - OutlineWidth), Math.Max(0, metrics.V(pad.Top) - OutlineWidth),
                                Math.Max(0, pad.Right - OutlineWidth), Math.Max(0, metrics.V(pad.Bottom) - OutlineWidth));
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
                Margin = new Thickness(0, 0, iconSize >= metrics.BigIcon ? 10 : 8, 0),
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
                FontFamily = GlyphFontFamily,
                FontSize = metrics.Font(10),
                Foreground = theme.SecondaryForeground,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(_chevron, 2);
            grid.Children.Add(_chevron);
        }

        Child = grid;
        ToolTipService.SetInitialShowDelay(this, 900);

        // Full text as a tooltip, shown only when the label is cut off with an ellipsis.
        ToolTip = MakeToolTip(theme, text, auto: true);
        ToolTipOpening += OnToolTipOpening;
    }

    /// <summary>
    /// While true, mouse enter/leave events do not move the highlight. Set during keyboard navigation so
    /// that rows scrolling under a resting mouse pointer do not steal the selection; cleared by the window
    /// as soon as the pointer really moves.
    /// </summary>
    public static bool HoverSuppressed { get; set; }

    private const string AutoToolTipTag = "SR.AutoToolTip";

    /// <summary>A tooltip that follows the menu theme (the default WPF tooltip is always light).</summary>
    public static ToolTip MakeToolTip(MenuTheme theme, object content, bool auto = false)
    {
        var tip = new ToolTip
        {
            Content = content,
            Background = theme.MenuBackground,
            Foreground = theme.MenuForeground,
            BorderBrush = theme.MenuBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 5),
            FontFamily = TextFontFamily,
            FontSize = 12,
            HasDropShadow = false,
            Tag = auto ? AutoToolTipTag : null,
        };
        try
        {
            if (MenuFactory.Styles?["SR.ToolTip"] is Style st) tip.Style = st;
        }
        catch { }
        return tip;
    }

    private void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        try
        {
            if (ToolTip is not ToolTip tip || !Equals(tip.Tag, AutoToolTipTag)) return; // caller-provided tooltip
            if (string.IsNullOrEmpty(Label.Text) || !IsLabelTrimmed())
            {
                e.Handled = true; // nothing is hidden: no tooltip
                return;
            }
            tip.Content = Label.Text;
        }
        catch
        {
            e.Handled = true;
        }
    }

    private bool IsLabelTrimmed()
    {
        if (Label.ActualWidth <= 0) return false;
        bool wraps = Label.TextWrapping != TextWrapping.NoWrap;
        var probe = new TextBlock
        {
            Text = Label.Text,
            FontFamily = Label.FontFamily,
            FontSize = Label.FontSize,
            FontWeight = Label.FontWeight,
            FontStyle = Label.FontStyle,
            TextWrapping = Label.TextWrapping,
        };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(Label));
        if (wraps)
        {
            // Wrapped label: cut off only if the full text needs more lines than MaxHeight allows.
            probe.Measure(new Size(Label.ActualWidth + 0.5, double.PositiveInfinity));
            return probe.DesiredSize.Height > Label.ActualHeight + 0.5;
        }
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width > Label.ActualWidth + 0.5;
    }

    /// <summary>
    /// Lets the label wrap onto a second line instead of being cut off at one; past two lines it still ends
    /// in an ellipsis (with the full text in the tooltip).
    /// </summary>
    public void AllowTwoLines()
    {
        Label.TextWrapping = TextWrapping.Wrap;
        // Segoe UI's natural line height is ~1.33 x the font size: 1.4 x 2 lets exactly two lines through
        // (a third would need ~4 x), and one-line rows keep their usual height (no fixed LineHeight).
        Label.MaxHeight = Math.Ceiling(Label.FontSize * 1.4 * 2);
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
    /// <summary>Opens this row's submenu with its first entry focused (keyboard: Right / Enter / Space).</summary>
    public Action? OpenSubmenuFromKeyboard { get; set; }
    /// <summary>For folders in the All Programs tree: whether the folder is open (null = not a folder).</summary>
    public bool? Expanded { get; set; }
    /// <summary>Set while this row's submenu is open: closes it.</summary>
    public Action? CloseSubmenu { get; set; }
    /// <summary>Shell path the icon was loaded from, so icons can be reloaded at another DPI.</summary>
    public string? IconPath { get; set; }
    /// <summary>Logical (DIP) size of the icon.</summary>
    public int IconLogicalSize { get; set; }
    /// <summary>True for a pinned item whose target no longer exists (drawn greyed out).</summary>
    public bool IsUnavailable { get; private set; }

    /// <summary>Greys the row out and replaces the tooltip with <paramref name="tip"/>.</summary>
    public void MarkUnavailable(string tip)
    {
        IsUnavailable = true;
        Label.Foreground = _theme.DisabledForeground;
        if (Icon != null) Icon.Opacity = 0.4;
        ToolTip = MakeToolTip(_theme, tip);
        ToolTipService.SetInitialShowDelay(this, 300);
    }

    /// <summary>Shows the row's tooltip right away for a few seconds (e.g. after trying to launch it).</summary>
    public void FlashToolTip()
    {
        try
        {
            if (ToolTip is not ToolTip tip) return;
            tip.PlacementTarget = this;
            tip.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            tip.IsOpen = true;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try { tip.IsOpen = false; } catch { }
            };
            timer.Start();
        }
        catch { }
    }

    public void SetChevron(string glyph)
    {
        if (_chevron != null) _chevron.Text = glyph;
    }

    /// <summary>Runs when the arrow itself is clicked; the rest of the row keeps its own action (null = one target).</summary>
    public Action? ChevronInvoked { get; set; }
    /// <summary>Width at the end of the row that counts as the arrow: more than the glyph, so it is easy to hit.</summary>
    private const double ChevronHitWidth = 30;

    /// <summary>Shows or hides an arrow that only some rows of a kind have.</summary>
    public bool ChevronVisible
    {
        set { if (_chevron != null) _chevron.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
    }

    /// <summary>The user started dragging this row. No click follows.</summary>
    public Action? DragStarted { get; set; }

    private bool _isNew;
    private FontWeight _weightWhenNotNew = FontWeights.Normal;
    /// <summary>Marks a newly installed program, or a folder that holds one.</summary>
    public bool IsNew
    {
        get => _isNew;
        set
        {
            if (_isNew == value) return;
            _isNew = value;
            if (_theme.NewBackground == null)
            {
                // Back to the weight the row had: "All Programs" and pinned programs are semi-bold, not normal.
                if (value) _weightWhenNotNew = Label.FontWeight;
                Label.FontWeight = value ? FontWeights.Bold : _weightWhenNotNew;
            }
            if (!_selected) Background = RestingBackground;
        }
    }

    private Brush RestingBackground => _isNew && _theme.NewBackground is { } b ? b : Brushes.Transparent;

    /// <summary>Highlights the row, as the mouse or the arrow keys do.</summary>
    public void Select() => _select(this);

    /// <summary>What a screen reader calls the row. Rows without text (the power arrow) go by their tooltip.</summary>
    public string SpokenName => Label.Text.Length > 0 ? Label.Text : (ToolTip as ToolTip)?.Content as string ?? "";

    /// <summary>The row as a sentence for screen readers: "Games, collapsed, 3 of 12".</summary>
    public string Describe(int position, int count) =>
        Describe(SpokenName, Expanded, OpenSubmenuFromKeyboard != null, IsUnavailable, position, count, IsNew);

    public static string Describe(string name, bool? expanded, bool submenu, bool unavailable, int position, int count, bool isNew = false) =>
        name
        + (isNew ? ", " + L.T("new") : "")
        + (unavailable ? ", " + L.T("no longer available") : "")
        + (expanded switch { true => ", " + L.T("expanded"), false => ", " + L.T("collapsed"), null => submenu ? ", " + L.T("submenu") : "" })
        + (position > 0 ? ", " + L.F("{0} of {1}", position, count) : "");

    /// <summary>Only runs when a screen reader or another automation client asks for the row.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>
    /// Presents the row as one menu item. Without it the row is just loose text to a screen reader, with the
    /// arrow glyph read out beside it, and nothing that can be opened.
    /// </summary>
    private sealed class Peer : FrameworkElementAutomationPeer, IInvokeProvider, IExpandCollapseProvider, ISelectionItemProvider
    {
        private readonly MenuRow _row;
        public Peer(MenuRow row) : base(row) { _row = row; }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.MenuItem;
        protected override string GetClassNameCore() => nameof(MenuRow);
        protected override string GetNameCore() => _row.SpokenName;
        protected override string GetHelpTextCore() => _row.IsUnavailable ? L.T("No longer available") : "";
        protected override List<AutomationPeer>? GetChildrenCore() => null; // name and glyph are not items of their own

        private bool HasSubmenu => _row.OpenSubmenuFromKeyboard != null;

        public override object? GetPattern(PatternInterface pattern) => pattern switch
        {
            PatternInterface.Invoke => _row.Invoked != null ? this : null,
            PatternInterface.ExpandCollapse => HasSubmenu || _row.Expanded != null ? this : null,
            PatternInterface.SelectionItem => this,
            _ => base.GetPattern(pattern),
        };

        // Automation calls must return at once, also when the action opens a menu or starts a program.
        private void Later(Action? action)
        {
            if (action != null) _row.Dispatcher.BeginInvoke(action);
        }

        void IInvokeProvider.Invoke() => Later(_row.Invoked);

        ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState =>
            (HasSubmenu ? _row.CloseSubmenu != null : _row.Expanded == true) ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        void IExpandCollapseProvider.Expand()
        {
            if (HasSubmenu) Later(_row.OpenSubmenuFromKeyboard);
            else if (_row.Expanded == false) Later(_row.Invoked);
        }

        void IExpandCollapseProvider.Collapse()
        {
            if (HasSubmenu) Later(_row.CloseSubmenu);
            else if (_row.Expanded == true) Later(_row.Invoked);
        }

        bool ISelectionItemProvider.IsSelected => _row.IsSelected;
        IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;
        void ISelectionItemProvider.Select() => _row.Select();
        void ISelectionItemProvider.AddToSelection() => _row.Select();
        void ISelectionItemProvider.RemoveFromSelection() { } // the highlight moves, it isn't taken away
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            Background = value ? _theme.Hover : RestingBackground;
            BorderBrush = value ? _theme.HoverOutline : Brushes.Transparent;
            var text = value ? _theme.HoverForeground : null;
            Label.Foreground = text ?? (IsUnavailable ? _theme.DisabledForeground : _theme.Foreground);
            if (_chevron != null) _chevron.Foreground = text ?? _theme.SecondaryForeground;
        }
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (HoverSuppressed) return;
        _select(this);
        Hovered?.Invoke();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        StartDragIfMoved(e); // a quick one is out of the row before the first move inside it
        _pressed = false;
        HoverEnded?.Invoke();
        if (HoverSuppressed) return;
        if (_selected) _select(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = true;
        _pressedAt = e.GetPosition(this);
        HoverEnded?.Invoke(); // or the submenu could open between pressing and releasing, and take the click
        e.Handled = true;
    }

    private Point _pressedAt;
    private bool PressedOnChevron => ChevronInvoked != null && _pressedAt.X >= ActualWidth - ChevronHitWidth;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        StartDragIfMoved(e);
    }

    private void StartDragIfMoved(MouseEventArgs e)
    {
        if (!_pressed || DragStarted == null || PressedOnChevron || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressed = false;
        DragStarted();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_pressed) return;
        _pressed = false;
        e.Handled = true;
        if (PressedOnChevron) ChevronInvoked!();
        else Invoked?.Invoke();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        ShowContextMenu();
    }

    /// <summary>
    /// Opens the right-click menu. From the keyboard (Apps key, Shift+F10) it opens next to the row
    /// with the first item highlighted, instead of wherever the mouse pointer happens to be.
    /// </summary>
    public void ShowContextMenu(bool fromKeyboard = false)
    {
        var menu = ContextMenuFactory?.Invoke();
        if (menu == null) return;
        menu.PlacementTarget = this;
        if (fromKeyboard)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.HorizontalOffset = Math.Min(40, Math.Max(0, ActualWidth / 4));
            menu.VerticalOffset = -2;
            menu.Opened += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                try
                {
                    if (!menu.IsOpen) return;
                    foreach (var item in menu.Items)
                    {
                        if (item is MenuItem mi && mi.IsEnabled && mi.Visibility == Visibility.Visible)
                        {
                            mi.Focus();
                            break;
                        }
                    }
                }
                catch { }
            }));
        }
        else
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        }
        menu.IsOpen = true;
    }
}
