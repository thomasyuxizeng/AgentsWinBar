using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Controls;

/// <summary>
/// The dashboard's arranging view: every card as a small tile in the layout's own columns, hidden cards dimmed and empty columns
/// there to drop into, with the column count, the optional sections and a way back to the default. It changes the live
/// <see cref="DashboardViewSettings"/> and says so with <see cref="LayoutChanged"/>. The page owns the drag itself.
/// </summary>
public sealed partial class ArrangeView : UserControl
{
    private const double StackActionsBelow = 720;
    /// <summary>A tile's five buttons and its padding.</summary>
    private const double MinColumnWidth = 166;
    private readonly CardDrag _drag;
    private readonly List<DragHandle> _handles = [];
    private readonly List<Button> _buttons = [];
    private readonly List<DragSurface> _surfaces = [];
    private DashboardViewSettings _view = new();
    private IReadOnlyList<DashboardProvider> _providers = [];
    private string _drawn = string.Empty;
    private bool _syncing;

    public event EventHandler? LayoutChanged;
    public event EventHandler? DoneRequested;

    internal ArrangeView(CardDrag drag)
    {
        InitializeComponent();
        _drag = drag;
        for (var c = 1; c <= DashboardViewSettings.MaxColumns; c++) ColumnsBox.Items.Add(c);
        SizeChanged += OnSizeChanged;
    }

    /// <summary>The columns and tiles on screen, for the drag.</summary>
    internal IReadOnlyList<DragSurface> Surfaces => _surfaces;

    private IReadOnlyList<string> CardIds => _providers.Select(p => p.Id).ToList();

    public void Update(DashboardViewSettings view, IReadOnlyList<DashboardProvider> providers)
    {
        _view = view;
        _providers = providers;
        var layout = DashboardLayoutPlanner.Columns(view, CardIds);
        var names = providers.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        _syncing = true;
        try
        {
            ColumnsBox.SelectedIndex = layout.Count - 1;
            AllowancesBox.IsChecked = view.ShowAllowances;
            SpendBox.IsChecked = view.ShowSpend;
            GraphsBox.IsChecked = view.ShowGraphs;
        }
        finally { _syncing = false; }
        ResetButton.IsEnabled = !view.IsDefaultLayout;

        var key = string.Join('/', layout.Select(c => string.Join('|', c.Select(slot =>
            $"{slot.Id}{(slot.Hidden ? "-" : "")}{names.GetValueOrDefault(slot.Id)?.DisplayName}{names.GetValueOrDefault(slot.Id)?.Plan}"))));
        if (key == _drawn) return;
        ClearTiles();
        _drawn = key;
        for (var c = 0; c < layout.Count; c++)
        {
            var stack = new StackPanel { Spacing = 8, MinHeight = 120 };
            stack.Children.Add(new TextBlock
            {
                Text = $"COLUMN {c + 1}", Style = (Style)Resources["SectionCaption"], Margin = new Thickness(2, 0, 0, 0)
            });
            var cards = new List<(string, FrameworkElement)>();
            for (var i = 0; i < layout[c].Count; i++)
            {
                var tile = BuildTile(layout[c][i], names.GetValueOrDefault(layout[c][i].Id), c, i, layout.Count, layout[c].Count);
                stack.Children.Add(tile);
                cards.Add((layout[c][i].Id, tile));
            }
            if (layout[c].Count == 0) stack.Children.Add(BuildDropTarget());
            var zone = new Border { Child = stack, Style = (Style)Resources["Zone"] };
            Tiles.Children.Add(zone);
            _surfaces.Add(new DragSurface(zone, 36, cards, Ends: true));
        }
        PlaceColumns(ActualWidth);
    }

    /// <summary>As many columns side by side as fit, the rest underneath, in reading order.</summary>
    private void PlaceColumns(double width)
    {
        var zones = Tiles.Children.Count;
        // Before the first layout there is no width yet: all of them, and OnSizeChanged corrects it
        var across = width > 0 ? ColumnLayoutMath.Columns(width, MinColumnWidth, Tiles.ColumnSpacing, zones) : Math.Max(1, zones);
        if (Tiles.ColumnDefinitions.Count != across)
        {
            Tiles.ColumnDefinitions.Clear();
            for (var c = 0; c < across; c++) Tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        var rows = (zones + across - 1) / across;
        if (Tiles.RowDefinitions.Count != rows)
        {
            Tiles.RowDefinitions.Clear();
            for (var r = 0; r < rows; r++) Tiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var i = 0; i < zones; i++)
        {
            var zone = (FrameworkElement)Tiles.Children[i];
            Grid.SetRow(zone, i / across);
            Grid.SetColumn(zone, i % across);
        }
    }

    public void Cleanup()
    {
        SizeChanged -= OnSizeChanged;
        ColumnsBox.SelectionChanged -= OnColumnsChanged;
        ResetButton.Click -= OnResetClicked;
        DoneButton.Click -= OnDoneClicked;
        AllowancesBox.Click -= OnSectionClicked;
        SpendBox.Click -= OnSectionClicked;
        GraphsBox.Click -= OnSectionClicked;
        ClearTiles();
        LayoutChanged = null;
        DoneRequested = null;
    }

    private void ClearTiles()
    {
        foreach (var handle in _handles) _drag.Detach(handle);
        foreach (var button in _buttons) button.Click -= OnTileAction;
        _handles.Clear();
        _buttons.Clear();
        _surfaces.Clear();
        Tiles.Children.Clear();
        Tiles.ColumnDefinitions.Clear();
        Tiles.RowDefinitions.Clear();
        _drawn = string.Empty;
    }

    private Grid BuildDropTarget()
    {
        var target = new Grid { Height = 72, Background = DashboardFormat.TransparentBrush };
        target.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = (Style)Resources["DropFrame"], StrokeDashArray = [4, 3] });
        target.Children.Add(new FontIcon { Style = (Style)Resources["Grip"], Glyph = "\uE710", HorizontalAlignment = HorizontalAlignment.Center });
        AutomationProperties.SetName(target, "Empty column. Drop a card here");
        ToolTipService.SetToolTip(target, "Drop a card here");
        return target;
    }

    private Border BuildTile(DashboardCardSlot slot, DashboardProvider? provider, int column, int index, int columns, int count)
    {
        var name = provider?.DisplayName ?? DashboardFormat.ProviderName(slot.Id);
        var grid = new Grid { RowSpacing = 4 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The whole top line picks the tile up
        var handle = new DragHandle { CardId = slot.Id, ColumnSpacing = 10 };
        handle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        handle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        handle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // The line itself takes the pointer, not what is on it: a finger on the name must not scroll the page
        handle.Children.Add(new FontIcon { Style = (Style)Resources["Grip"], Glyph = "\uE76F", IsHitTestVisible = false });
        var icon = new Viewbox
        {
            Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Child = new PathIcon { Data = DashboardFormat.Icon(slot.Id), Style = (Style)Resources["TileIcon"] }
        };
        Grid.SetColumn(icon, 1);
        handle.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        ToolTipService.SetToolTip(handle, string.IsNullOrWhiteSpace(provider?.Plan) ? $"{name}\nDrag to move this card" : $"{name} · {provider.Plan}\nDrag to move this card");
        // Two lines: cut to one, every account of a provider would read "Claude ·…" in a narrow window
        text.Children.Add(new TextBlock
        {
            Text = name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var detail = slot.Hidden ? "Hidden" : provider?.Plan ?? string.Empty;
        if (detail.Length > 0) text.Children.Add(new TextBlock { Text = detail, Style = (Style)Resources["Quiet"] });
        Grid.SetColumn(text, 2);
        handle.Children.Add(text);
        _drag.Attach(handle);
        _handles.Add(handle);
        grid.Children.Add(handle);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(TileButton("\uE70E", $"Move {name} up", "up", slot.Id, index > 0));
        actions.Children.Add(TileButton("\uE70D", $"Move {name} down", "down", slot.Id, index < count - 1));
        actions.Children.Add(TileButton("\uE76B", $"Move {name} to the column on the left", "left", slot.Id, column > 0));
        actions.Children.Add(TileButton("\uE76C", $"Move {name} to the column on the right", "right", slot.Id, column < columns - 1));
        actions.Children.Add(TileButton(slot.Hidden ? "\uE7B3" : "\uED1A", slot.Hidden ? $"Show {name}" : $"Hide {name}",
            slot.Hidden ? "show" : "hide", slot.Id, true,
            slot.Hidden ? null : "Also leaves Where to work next and the graphs. Its spend still counts."));
        Grid.SetRow(actions, 1);
        grid.Children.Add(actions);

        var tile = new Border { Child = grid, Style = (Style)Resources["Tile"], Opacity = slot.Hidden ? 0.55 : 1 };
        AutomationProperties.SetName(tile, slot.Hidden ? $"{name}, hidden" : name);
        return tile;
    }

    private Button TileButton(string glyph, string label, string action, string id, bool enabled, string? note = null)
    {
        var button = new Button
        {
            Content = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = glyph, FontSize = 12 },
            Padding = new Thickness(6, 6, 6, 6), MinWidth = 0, Background = DashboardFormat.TransparentBrush, BorderThickness = new Thickness(0),
            Tag = (action, id), IsEnabled = enabled
        };
        // An arrow with nowhere to go is only dimmed; the default disabled fill would make it stand out
        button.Resources["ButtonBackgroundDisabled"] = DashboardFormat.TransparentBrush;
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, note == null ? label : $"{label}\n{note}");
        if (note != null) AutomationProperties.SetHelpText(button, note);
        button.Click += OnTileAction;
        _buttons.Add(button);
        return button;
    }

    private void OnTileAction(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: (string action, string id) }) return;
            var ids = CardIds;
            var (column, index) = DashboardLayoutPlanner.Position(_view, ids, id);
            if (column < 0) return;
            var changed = action switch
            {
                "up" => DashboardLayoutPlanner.Move(_view, ids, id, column, index - 1),
                // Counted with the card still in place, so two down is just below the next card
                "down" => DashboardLayoutPlanner.Move(_view, ids, id, column, index + 2),
                "left" => DashboardLayoutPlanner.Move(_view, ids, id, column - 1, index),
                "right" => DashboardLayoutPlanner.Move(_view, ids, id, column + 1, index),
                "hide" => DashboardLayoutPlanner.SetHidden(_view, ids, id, true),
                "show" => DashboardLayoutPlanner.SetHidden(_view, ids, id, false),
                _ => false
            };
            if (!changed) return;
            Changed();
            // The tile was rebuilt somewhere else: the keyboard stays on the same arrow, or on one that still works
            (_buttons.FirstOrDefault(b => b.IsEnabled && b.Tag is (string a, string i) && i == id && a == action)
                ?? _buttons.FirstOrDefault(b => b.IsEnabled && b.Tag is (string _, string i) && i == id))?.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) { App.LogHandled("Dashboard arrange action failed", ex); }
    }

    private void Changed()
    {
        Update(_view, _providers);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnColumnsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        try
        {
            var count = ColumnsBox.SelectedIndex + 1;
            if (count >= 1 && DashboardLayoutPlanner.SetColumnCount(_view, CardIds, count)) Changed();
        }
        catch (Exception ex) { App.LogHandled("Dashboard column count change failed", ex); }
    }

    private void OnSectionClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            _view.ShowAllowances = AllowancesBox.IsChecked == true;
            _view.ShowSpend = SpendBox.IsChecked == true;
            _view.ShowGraphs = GraphsBox.IsChecked == true;
            Changed();
        }
        catch (Exception ex) { App.LogHandled("Dashboard section change failed", ex); }
    }

    private void OnResetClicked(object sender, RoutedEventArgs e)
    {
        try { if (DashboardLayoutPlanner.Reset(_view)) Changed(); }
        catch (Exception ex) { App.LogHandled("Dashboard layout reset failed", ex); }
    }

    private void OnDoneClicked(object sender, RoutedEventArgs e) => DoneRequested?.Invoke(this, EventArgs.Empty);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            var stacked = e.NewSize.Width < StackActionsBelow;
            Grid.SetRow(Actions, stacked ? 1 : 0);
            Grid.SetColumn(Actions, stacked ? 0 : 1);
            Actions.Margin = new Thickness(0, stacked ? 12 : 0, 0, 0);
            Grid.SetRow(Sections, stacked ? 2 : 1);
            PlaceColumns(e.NewSize.Width);
        }
        catch (Exception ex) { App.LogHandled("Dashboard arrange layout failed", ex); }
    }
}
