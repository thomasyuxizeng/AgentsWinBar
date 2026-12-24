using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace AgentsWinBar.Controls;

/// <summary>
/// The period's estimated spend across providers: the total and how it compares with the period before, where it went (by provider,
/// model or day) and what it is worth against the plans' prices the owner entered. Changes are made on the live
/// <see cref="DashboardViewSettings"/> and announced with <see cref="ViewChanged"/>.
/// </summary>
public sealed partial class SpendCard : UserControl
{
    /// <summary>With "Other models" the card stays about as tall as the one beside it.</summary>
    private const int MaxModels = 4;
    private DashboardSnapshot? _snapshot;
    private DashboardViewSettings _view = new();
    private IReadOnlyList<SpendRow> _rows = [];
    private IReadOnlyList<SpendDay> _days = [];
    private IReadOnlyList<DashboardProvider> _dayProviders = [];
    private string _daysDrawn = string.Empty;
    private bool _syncing;
    private bool _disposed;

    /// <summary>The split or a plan price changed; the window saves it.</summary>
    public event EventHandler? ViewChanged;

    public SpendCard() => InitializeComponent();

    public void Update(DashboardSnapshot snapshot, DashboardViewSettings view)
    {
        if (_disposed) return;
        _snapshot = snapshot;
        _view = view;
        _syncing = true;
        try
        {
            var item = GroupBar.Items[(int)view.SpendBy];
            if (!ReferenceEquals(GroupBar.SelectedItem, item)) GroupBar.SelectedItem = item;
        }
        finally { _syncing = false; }
        Render();
    }

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        GroupBar.SelectionChanged -= OnGroupChanged;
        Days.SizeChanged -= OnDaysSizeChanged;
        PricesButton.Click -= OnPricesClicked;
        ClearDays();
        Rows.Children.Clear();
        Legend.Children.Clear();
        ViewChanged = null;
        _snapshot = null;
    }

    private DateOnly Today => DateOnly.FromDateTime(DashboardValues.Utc(_snapshot!.GeneratedAtUtc).ToLocalTime());

    private void Render()
    {
        if (_snapshot is not { } snapshot) return;
        var s = snapshot.Summary;
        DashboardFormat.SetText(Total, DashboardFormat.Money(s.TotalCostRange, s.CostCurrency));
        // A period reaching back before the cost data says from when it counts, like the provider cards
        var coveredFrom = snapshot.Providers.Select(p => p.Cost?.RangeCoveredFrom).Max();
        DashboardFormat.SetText(Period, s.CostRangeDays <= 1 ? "  today" : coveredFrom is { } from ? $"  since {from:d MMM}" : $"  {s.CostRangeDays} days");
        var trend = DashboardInsights.TrendText(s.TotalCostRange, s.TotalCostPreviousRange, s.CostRangeDays, s.CostCurrency);
        // With Today picked the period before is yesterday, a whole day against part of one: an amount, not a change
        var today = s.CostRangeDays <= 1;
        var change = today ? s.TotalCostPreviousRange is > 0 and { } before ? $"Yesterday {DashboardFormat.Money(before, s.CostCurrency)}" : string.Empty
            : DashboardInsights.TrendShort(s.TotalCostRange, s.TotalCostPreviousRange, s.CostRangeDays);
        var tokens = DashboardFormat.TokenCount(s.TotalTokensRange);
        DashboardFormat.SetText(Trend, change);
        DashboardFormat.SetVisible(Trend, change.Length > 0);
        var weight = today ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        if (Trend.FontWeight.Weight != weight.Weight) Trend.FontWeight = weight;
        DashboardFormat.SetText(Tokens, tokens);
        var trendTip = trend is null ? tokens : $"{trend}\n{tokens}";
        if (ToolTipService.GetToolTip(TrendPanel) as string != trendTip)
        {
            ToolTipService.SetToolTip(TrendPanel, trendTip);
            AutomationProperties.SetName(Trend, trend ?? string.Empty);
        }
        var glyph = DashboardFormat.TrendGlyph(DashboardInsights.TrendDirection(s.TotalCostRange, s.TotalCostPreviousRange, s.CostRangeDays));
        if (TrendIcon.Glyph != glyph) TrendIcon.Glyph = glyph;
        DashboardFormat.SetVisible(TrendIcon, glyph.Length > 0);

        var byDay = _view.SpendBy == SpendGrouping.Day;
        DashboardFormat.SetVisible(Rows, !byDay);
        DashboardFormat.SetVisible(DaysPanel, byDay);
        if (byDay) UpdateDays(snapshot);
        else UpdateRows(_view.SpendBy == SpendGrouping.Model ? DashboardInsights.SpendByModel(snapshot.Providers, MaxModels)
            : DashboardInsights.SpendByProvider(snapshot.Providers, _view.PlanPrices, Today), s.CostCurrency);

        var value = DashboardInsights.Value(snapshot.Providers, _view.PlanPrices, Today);
        DashboardFormat.SetText(ValueMultiple, value is { } v ? DashboardInsights.MultipleText(v.Multiple) : string.Empty);
        DashboardFormat.SetText(ValueNote, value is { } w ? $" plan price  {CostFormatter.Money(w.MonthlyTotal, s.CostCurrency).Replace(".00", string.Empty)}/mo" : string.Empty);
        var worth = value is { } x ? $"Worth {DashboardInsights.MultipleText(x.Multiple)} what you pay ({DashboardFormat.Money(x.MonthlyTotal, s.CostCurrency)} a month)\n" +
            "This period's use at list prices against your plans' prices for the same days.\nUse of accounts without logs on this PC is not included." : null;
        if (ToolTipService.GetToolTip(ValueText) as string != worth)
        {
            ToolTipService.SetToolTip(ValueText, worth);
            AutomationProperties.SetName(ValueText, worth?.Replace("\n", ". ") ?? string.Empty);
        }
        // "+" while a price is missing, so there is nothing to compare with yet
        var button = value != null ? "Plan prices" : "+ Plan prices";
        if (PricesButton.Content as string != button) PricesButton.Content = button;
        Grid.SetColumn(PricesButton, value != null ? 1 : 0);
        PricesButton.Margin = value != null ? new Thickness(0, 0, -8, 0) : new Thickness(-8, 0, 0, 0);
    }

    // ---- By provider or model ----

    private void UpdateRows(IReadOnlyList<SpendRow> rows, string currency)
    {
        if (_rows.SequenceEqual(rows) && Rows.Children.Count == (rows.Count > 0 ? rows.Count + 1 : 0)) return;
        _rows = rows;
        foreach (var child in Rows.Children) ToolTipService.SetToolTip(child, null);
        Rows.Children.Clear();
        // The multiple's column exists only when some row has one, so the bars use the space otherwise
        var multiples = rows.Any(r => r.PlanMultiple.HasValue);
        var largest = rows.Count > 0 ? rows.Max(r => r.Percent) : 0;
        // One width for every amount, or the bars beside them would not line up
        var amountWidth = Math.Max(64, rows.Select(r => DashboardFormat.Money(r.Cost, currency).Length).DefaultIfEmpty(0).Max() * 7.6);
        if (rows.Count > 0) Rows.Children.Add(BuildCaptions(multiples, amountWidth));
        foreach (var row in rows) Rows.Children.Add(BuildRow(row, currency, largest, multiples, amountWidth));
    }

    /// <summary>The rows' columns: icon, name, bar, cost, share and, when a price is known, the multiple of the plan.</summary>
    private Grid RowGrid(bool multiples, double amountWidth)
    {
        var grid = new Grid { ColumnSpacing = 8, Background = DashboardFormat.TransparentBrush };
        void Column(double width, GridUnitType unit) => grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, unit) });
        Column(16, GridUnitType.Pixel);
        Column(_view.SpendBy == SpendGrouping.Model ? 1.6 : 1, GridUnitType.Star);
        Column(1, GridUnitType.Star);
        Column(amountWidth, GridUnitType.Pixel);
        Column(34, GridUnitType.Pixel);
        if (multiples) Column(44, GridUnitType.Pixel);
        return grid;
    }

    private Grid BuildCaptions(bool multiples, double amountWidth)
    {
        var grid = RowGrid(multiples, amountWidth);
        foreach (var (text, column) in multiples ? new[] { ("Cost", 3), ("Share", 4), ("vs plan", 5) } : [("Cost", 3), ("Share", 4)])
        {
            var caption = new TextBlock { Text = text, Style = (Style)Resources["ColumnCaption"] };
            Grid.SetColumn(caption, column);
            grid.Children.Add(caption);
        }
        return grid;
    }

    private Grid BuildRow(SpendRow row, string currency, double largest, bool multiples, double amountWidth)
    {
        var grid = RowGrid(multiples, amountWidth);
        void Add(FrameworkElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        if (row.ProviderId.Length > 0)
            Add(new Viewbox { Width = 14, Height = 14, Child = new PathIcon { Data = DashboardFormat.Icon(row.ProviderId), Style = (Style)Resources["RowIcon"] } }, 0);
        Add(new TextBlock { Text = row.Name, Style = (Style)Resources["RowText"] }, 1);

        // Relative to the largest row, so small shares can still be told apart; the percentage says the share itself
        var share = largest > 0 ? Math.Clamp(row.Percent / largest * 100, 1, 100) : 0;
        var bar = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - share, GridUnitType.Star) });
        var track = new Border { Style = (Style)Resources["RowTrack"] };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = DashboardFormat.ProviderBrush(row.ProviderId) });
        Add(bar, 2);

        Add(new TextBlock { Text = DashboardFormat.Money(row.Cost, currency), Style = (Style)Resources["RowText"], TextAlignment = TextAlignment.Right }, 3);
        Add(new TextBlock { Text = row.Percent < 1 ? "<1%" : $"{row.Percent:0}%", Style = (Style)Resources["RowQuiet"] }, 4);
        if (row.PlanMultiple is { } multiple)
            Add(new TextBlock { Text = DashboardInsights.MultipleText(multiple), Style = (Style)Resources["RowText"], TextAlignment = TextAlignment.Right }, 5);

        var tip = $"{row.Name}: {DashboardFormat.Money(row.Cost, currency)}, {row.Percent:0.#}% of the spend"
            + (row.PlanMultiple is { } m ? $"\nWorth {DashboardInsights.MultipleText(m)} the plan's price for the same days" : string.Empty);
        ToolTipService.SetToolTip(grid, tip);
        AutomationProperties.SetName(grid, tip.Replace("\n", ". "));
        return grid;
    }

    // ---- By day ----

    private void UpdateDays(DashboardSnapshot snapshot)
    {
        _dayProviders = snapshot.Providers.Where(p => p.Cost is { Daily.Count: > 0 })
            .OrderBy(p => DashboardLayoutPlanner.ProviderRank(DashboardLayoutPlanner.BaseProvider(p.Id))).ToList();
        _days = DashboardInsights.SpendByDay(_dayProviders);
        DrawDays();
    }

    private void OnDaysSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try { DrawDays(); }
        catch (Exception ex) { App.LogHandled("Dashboard spend chart failed", ex); }
    }

    private void ClearDays()
    {
        foreach (var child in Days.Children) ToolTipService.SetToolTip(child, null);
        Days.Children.Clear();
        _daysDrawn = string.Empty;
    }

    private void DrawDays()
    {
        if (_days.Count == 0 || Days.ActualWidth <= 0) return;
        var currency = _snapshot?.Summary.CostCurrency ?? "USD";
        var key = $"{Days.ActualWidth:0}|{string.Join('|', _dayProviders.Select(p => p.Id))}|{string.Join('|', _days.Select(d => string.Join(',', d.Costs)))}|{_days[0].Date}";
        if (key == _daysDrawn) return;
        ClearDays();
        _daysDrawn = key;
        var max = Math.Max(0.01m, _days.Max(d => d.Total));
        var slot = Days.ActualWidth / _days.Count;
        var width = Math.Max(1, slot - Math.Min(3, slot / 4));
        for (var i = 0; i < _days.Count; i++)
        {
            var day = _days[i];
            var y = Days.Height;
            for (var p = 0; p < day.Costs.Count; p++)
            {
                if (day.Costs[p] <= 0) continue;
                var height = (double)(day.Costs[p] / max) * Days.Height;
                // A hairline between the stacked parts, unless the part is thinner than that
                var part = new Rectangle { Width = width, Height = Math.Max(0.5, height > 3 ? height - 1 : height), Fill = DashboardFormat.ProviderBrush(_dayProviders[p].Id) };
                y -= height;
                Canvas.SetLeft(part, i * slot);
                Canvas.SetTop(part, y);
                Days.Children.Add(part);
            }
            // The whole slot answers to the pointer, not only the bar
            var hit = new Rectangle { Width = slot, Height = Days.Height, Fill = DashboardFormat.TransparentBrush };
            Canvas.SetLeft(hit, i * slot);
            ToolTipService.SetToolTip(hit, $"{day.Date:ddd d MMM}: {DashboardFormat.Money(day.Total, currency)}" + string.Concat(
                day.Costs.Select((c, p) => c > 0 ? $"\n{_dayProviders[p].DisplayName} {DashboardFormat.Money(c, currency)}" : string.Empty)));
            Days.Children.Add(hit);
        }
        DashboardFormat.SetText(DaysFrom, $"{_days[0].Date:d MMM}");
        DashboardFormat.SetText(DaysTo, $"{_days[^1].Date:d MMM}");
        Legend.Children.Clear();
        foreach (var provider in _dayProviders)
        {
            var entry = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            entry.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = DashboardFormat.ProviderBrush(provider.Id), VerticalAlignment = VerticalAlignment.Center });
            entry.Children.Add(new TextBlock { Text = provider.DisplayName, Style = (Style)Resources["RowQuiet"] });
            Legend.Children.Add(entry);
        }
        var peak = _days.MaxBy(d => d.Total)!;
        AutomationProperties.SetName(DaysPanel, $"Spend by day, {_days[0].Date:d MMM} to {_days[^1].Date:d MMM}. Highest: {DashboardFormat.Money(peak.Total, currency)} on {peak.Date:d MMM}");
    }

    // ---- What the owner changes ----

    private void OnGroupChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_disposed || _syncing) return;
        try
        {
            var index = sender.Items.IndexOf(sender.SelectedItem);
            if (index < 0 || (SpendGrouping)index == _view.SpendBy) return;
            _view.SpendBy = (SpendGrouping)index;
            Render();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) { App.LogHandled("Dashboard spend split failed", ex); }
    }

    /// <summary>A small form with one price per account. Saved when it closes, so a half-typed number is never used.</summary>
    private void OnPricesClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_snapshot is not { } snapshot) return;
            var panel = new StackPanel { Spacing = 8, Width = 340 };
            panel.Children.Add(new TextBlock { Text = $"Plan prices, {snapshot.Summary.CostCurrency} a month", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var boxes = new List<(string Id, NumberBox Box)>();
            foreach (var provider in snapshot.Providers)
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                var label = string.IsNullOrWhiteSpace(provider.Plan) ? provider.DisplayName : $"{provider.DisplayName} ({provider.Plan})";
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var box = new NumberBox
                {
                    Minimum = 0, Maximum = (double)DashboardViewSettings.MaxPlanPrice, PlaceholderText = "Not set",
                    Value = _view.PlanPrices.TryGetValue(provider.Id, out var price) ? (double)price : double.NaN
                };
                AutomationProperties.SetName(box, $"{label}, price a month");
                Grid.SetColumn(box, 1);
                row.Children.Add(box);
                panel.Children.Add(row);
                boxes.Add((provider.Id, box));
            }
            panel.Children.Add(new TextBlock
            {
                Text = "Compared with your use at list prices.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7
            });
            var flyout = new Flyout { Content = panel, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
            void Closed(object? s, object args)
            {
                flyout.Closed -= Closed;
                try { SavePrices(boxes); }
                catch (Exception ex) { App.LogHandled("Saving the plan prices failed", ex); }
            }
            flyout.Closed += Closed;
            flyout.ShowAt(PricesButton);
        }
        catch (Exception ex) { App.LogHandled("Dashboard plan prices failed", ex); }
    }

    private void SavePrices(IReadOnlyList<(string Id, NumberBox Box)> boxes)
    {
        if (_disposed) return;
        var changed = false;
        foreach (var (id, box) in boxes)
        {
            var price = double.IsFinite(box.Value) ? Math.Round((decimal)box.Value, 2) : 0;
            if (price == _view.PlanPrices.GetValueOrDefault(id)) continue;
            if (price > 0) _view.PlanPrices[id] = price; else _view.PlanPrices.Remove(id);
            changed = true;
        }
        if (!changed) return;
        Render();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }
}
