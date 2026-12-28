using AgentsWinBar.Controls;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Views;

/// <summary>A provider's graphs switched on or off from the dashboard's graphs section.</summary>
public sealed record GraphVisibilityChange(string ProviderId, bool Visible);

/// <summary>
/// The dashboard's content: toolbar, what needs attention, where to work next and the combined spend, one card per account in the
/// owner's columns, the graphs under them, and diagnostics in an expander; or the arranging view in place of all that. It only draws a <see cref="DashboardSnapshot"/>; fetching and timers
/// live in <see cref="DashboardAppWindow"/>.
/// </summary>
public sealed partial class DashboardPage : Page
{
    /// <summary>Three panels fit side by side at the default 1350 DIP window (content about 1290 wide).</summary>
    private const double MinPanelWidth = 380;
    private const double ColumnGap = 16;

    private readonly Dictionary<string, DashboardProviderPanel> _panels = new();
    private readonly List<StackPanel> _columnStacks = new();
    /// <summary>The cards on screen, column by column: the graphs below use the same columns.</summary>
    private IReadOnlyList<IReadOnlyList<string>> _drawn = [];
    private readonly Dictionary<string, DashboardGraphCard> _graphCards = new();
    private readonly Dictionary<string, ToggleButton> _graphToggles = new();
    private readonly HashSet<string> _hiddenGraphs = new(StringComparer.OrdinalIgnoreCase);
    private string _graphsArranged = string.Empty;
    private DashboardSnapshot? _snapshot;
    private IReadOnlyList<AttentionItem> _attention = [];
    private DashboardDiagnostics? _pendingDiagnostics;
    private string _arrangedKey = string.Empty;
    private bool _disposed;
    private bool? _isBusy;
    /// <summary>The owner's arrangement and choices: the live settings object, changed here and saved by the window.</summary>
    private DashboardViewSettings _view = new();
    private readonly CardDrag _drag;
    /// <summary>The arranging view while it is open; it takes the place of everything else on the page.</summary>
    private ArrangeView? _arrange;
    private bool _syncingRange;

    public event EventHandler? RefreshRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler<bool>? TopmostChanged;
    public event EventHandler<bool>? FullScreenChanged;
    public event EventHandler<GraphVisibilityChange>? GraphVisibilityChanged;
    /// <summary>The arrangement, a choice or the cost period changed (true: the period, so the figures need a new snapshot); the window saves it.</summary>
    public event EventHandler<bool>? ViewChanged;

    public DashboardSnapshot? CurrentSnapshot => _snapshot;

    public DashboardPage()
    {
        InitializeComponent();
        foreach (var days in DashboardViewSettings.RangeChoices)
        {
            var item = new SelectorBarItem { Text = DashboardInsights.RangeShortLabel(days), Tag = days };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"Period: {DashboardInsights.RangeLabel(days).ToLowerInvariant()}");
            RangeBar.Items.Add(item);
        }
        _drag = new CardDrag(DragOverlay, DropLine, DragLabel, DragLabelIcon, DragLabelText, MainScroll,
            () => _arrange?.Surfaces ?? CardSurfaces(), id => _snapshot?.Providers.FirstOrDefault(p => p.Id == id)?.DisplayName ?? DashboardFormat.ProviderName(id));
        _drag.Ended += OnCardDropped;
        Allowances.Opened += OnAllowanceOpened;
        Spend.ViewChanged += OnSpendViewChanged;
        SelectRange(_view.CostRangeDays);
        SelectGraphs();
        AttentionRepeater.ElementPrepared += OnAttentionElementPrepared;
        AttentionRepeater.ElementClearing += OnAttentionElementClearing;
        DiagnosticsExpander.Expanding += OnDiagnosticsExpanding;
    }

    private void OnAttentionElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_disposed || args.Element is not HyperlinkButton hb) return;
        hb.Click -= OnAttentionClicked;
        hb.Click += OnAttentionClicked;
    }

    private void OnAttentionElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is HyperlinkButton hb) hb.Click -= OnAttentionClicked;
    }

    private void DetachAttentionClicks(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is HyperlinkButton hb) hb.Click -= OnAttentionClicked;
            DetachAttentionClicks(child);
        }
    }

    /// <summary>Recursively tears down all child panels, charts, toggles, repeaters, and event subscriptions on window close.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        MainScroll.SizeChanged -= OnScrollSizeChanged;
        RefreshButton.Click -= OnRefreshClicked;
        TopmostToggle.Click -= OnTopmostClicked;
        FullScreenToggle.Click -= OnFullScreenClicked;
        SettingsButton.Click -= OnSettingsClicked;
        RangeBar.SelectionChanged -= OnRangeSelectionChanged;
        GraphsBar.SelectionChanged -= OnGraphsBarChanged;
        ArrangeToggle.Click -= OnArrangeClicked;
        _drag.Cancel();
        _drag.Ended -= OnCardDropped;
        CloseArrangeView();
        Allowances.Cleanup();
        Spend.Cleanup();
        TopGrid.Children.Clear();

        SetBusy(false);
        AttentionRepeater.ElementPrepared -= OnAttentionElementPrepared;
        AttentionRepeater.ElementClearing -= OnAttentionElementClearing;
        DetachAttentionClicks(AttentionRepeater);
        // Clearing ItemsSource releases the items. Never set ItemTemplate to null: ItemsRepeater rejects it
        // (E_INVALIDARG), and the throw skipped the rest of this cleanup.
        AttentionRepeater.ItemsSource = null;
        AttentionCard.Child = null;
        _attention = [];
        _snapshot = null;

        foreach (var panel in _panels.Values) RemovePanel(panel);
        _panels.Clear();
        foreach (var stack in _columnStacks) stack.Children.Clear();
        _columnStacks.Clear();
        ProvidersGrid.Children.Clear();
        ProvidersGrid.ColumnDefinitions.Clear();

        foreach (var card in _graphCards.Values) card.Cleanup();
        _graphCards.Clear();
        foreach (var toggle in _graphToggles.Values) toggle.Click -= OnGraphToggleClicked;
        _graphToggles.Clear();
        GraphToggles.Children.Clear();
        GraphsGrid.Children.Clear();
        GraphsGrid.ColumnDefinitions.Clear();
        _drawn = [];

        DiagnosticsExpander.Expanding -= OnDiagnosticsExpanding;
        DiagnosticsExpander.Loaded -= OnDiagnosticsLoaded;
        DiagnosticsExpander.IsExpanded = false;
        _pendingDiagnostics = null;
        Diagnostics.Cleanup();
        DiagnosticsExpander.Content = null;
        DiagnosticsExpander.Header = null;
        ContentStack.Children.Clear();
        _isBusy = null;
        DataContext = null;
    }

    public void SetBusy(bool busy)
    {
        if (_isBusy == busy) return;
        _isBusy = busy;
        RefreshRing.IsActive = busy;
        RefreshRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RefreshIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.IsEnabled = !busy;
    }

    public void SetFullScreen(bool on)
    {
        if (!_disposed) FullScreenToggle.IsChecked = on;
    }

    /// <summary>
    /// The owner's arrangement and cost period (the live <see cref="AppSettings.Dashboard"/>). Changes made here are made
    /// on it and announced with <see cref="ViewChanged"/>; a changed object (from Settings) re-arranges what it affects.
    /// </summary>
    public void SetView(DashboardViewSettings? view)
    {
        if (_disposed) return;
        _view = view ?? new DashboardViewSettings();
        SelectRange(_view.CostRangeDays);
        SelectGraphs();
    }

    public void Update(DashboardSnapshot snapshot)
    {
        if (_disposed) return;
        _snapshot = snapshot;
        UpdateSubtitle(snapshot.Summary);
        UpdateSummary(snapshot);
        if (DiagnosticsExpander.IsExpanded)
        {
            _pendingDiagnostics = null;
            if (!DashboardContent.DiagnosticsEquals(Diagnostics.Data, snapshot.Diagnostics)) Diagnostics.Data = snapshot.Diagnostics;
            else Diagnostics.RefreshTimes();
        }
        else
        {
            _pendingDiagnostics = snapshot.Diagnostics;
        }
        UpdateDiagnosticsSummary(snapshot.Diagnostics);
        UpdateProviders(snapshot.Providers);
        UpdateGraphs(snapshot.Providers);
        // Not under a pointer that is carrying a tile; the drop updates the view itself
        if (!_drag.IsActive) _arrange?.Update(_view, snapshot.Providers);
    }

    public void ApplyClockTick(DashboardSnapshot updated)
    {
        if (_disposed) return;
        _snapshot = updated;
        UpdateSubtitle(updated.Summary);
        UpdateSummary(updated);
        foreach (var provider in updated.Providers)
        {
            if (_panels.TryGetValue(provider.Id, out var panel))
                panel.ApplyClockTick(provider);
        }
        if (DiagnosticsExpander.IsExpanded) Diagnostics.RefreshTimes();
    }

    /// <summary>The expander's name is not on its button, which is what a screen reader lands on.</summary>
    private void OnDiagnosticsLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (FindButton(DiagnosticsExpander) is { } header) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, "Diagnostics");
        }
        catch (Exception ex) { App.LogHandled("Naming the diagnostics header failed", ex); }

        static ToggleButton? FindButton(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if ((child as ToggleButton ?? FindButton(child)) is { } found) return found;
            }
            return null;
        }
    }

    private void OnDiagnosticsExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (_disposed) return;
        var pending = _pendingDiagnostics;
        _pendingDiagnostics = null;
        try
        {
            // Nothing new since it was last open: its relative times were not refreshed while it was collapsed
            if (pending == null || DashboardContent.DiagnosticsEquals(Diagnostics.Data, pending)) Diagnostics.RefreshTimes();
            else Diagnostics.Data = pending;
        }
        catch (Exception ex) { App.LogHandled("Dashboard diagnostics expand failed", ex); }
    }

    /// <summary>The providers whose graphs the user switched off (from settings); redraws the graphs section when it changed.</summary>
    public void SetHiddenGraphs(IEnumerable<string> providerIds)
    {
        if (_disposed) return;
        var hidden = new HashSet<string>(providerIds, StringComparer.OrdinalIgnoreCase);
        if (hidden.SetEquals(_hiddenGraphs)) return;
        _hiddenGraphs.Clear();
        _hiddenGraphs.UnionWith(hidden);
        if (_snapshot != null) UpdateGraphs(_snapshot.Providers);
    }

    public void RefreshTimes()
    {
        if (_disposed || _snapshot == null) return;
        UpdateSubtitle(_snapshot.Summary);
        foreach (var panel in _panels.Values) panel.RefreshTimes();
        if (DiagnosticsExpander.IsExpanded) Diagnostics.RefreshTimes();
    }

    /// <summary>
    /// The toolbar's "Updated 1m ago", with the clock time, the next refresh and the interval in the tooltip. It is redrawn by the
    /// dashboard window's 30-second clock (a fresh snapshot each tick, stopped while the window is minimised or closed), so the ages tick.
    /// </summary>
    private void UpdateSubtitle(DashboardSummary summary)
    {
        var lines = new List<string>(3);
        var next = summary.NextRefreshUtc.HasValue ? $"Next refresh: {DashboardFormat.In(summary.NextRefreshUtc)}" : string.Empty;
        if (summary.LastRefreshUtc is { } last)
        {
            DashboardFormat.SetText(SubtitleText, $"Updated {DashboardFormat.Ago(last)}");
            lines.Add($"Updated: {DashboardFormat.LocalClock(last)}, {DashboardFormat.Ago(last)}");
            if (next.Length > 0) lines.Add(next);
            // "faster while Claude is in use" replaces the interval while the per-provider schedule speeds a provider up.
            // Claude alone at a 1-minute interval is held to its floor: that is its interval, not an idle back-off.
            var every = Math.Max(summary.RefreshIntervalSeconds, summary.MinimumRefreshIntervalSeconds);
            lines.Add("Interval: " + (RefreshCadence.Caption(summary.FasterWhileInUse, summary.FasterNearLimit) ??
                (summary.EffectiveRefreshIntervalSeconds > every
                    ? $"every {DashboardFormat.Seconds(summary.EffectiveRefreshIntervalSeconds)} while usage is idle"
                    : $"every {DashboardFormat.Seconds(every)}")));
        }
        else DashboardFormat.SetText(SubtitleText, "Waiting for the first refresh…");
        SetTip(SubtitleText, string.Join('\n', lines));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SubtitleText, string.Join(". ", lines));
        SetTip(RefreshButton, next.Length > 0 ? $"Refresh now\n{next}" : "Refresh now");
    }

    private static void SetTip(FrameworkElement element, string tip)
    {
        if (!string.Equals(ToolTipService.GetToolTip(element) as string ?? string.Empty, tip, StringComparison.Ordinal))
            ToolTipService.SetToolTip(element, tip.Length > 0 ? tip : null);
    }

    /// <summary>
    /// Everything above the cards: what needs attention across providers (each entry scrolls to its provider), where to work next
    /// and, when two or more providers report cost, the combined spend. With nothing wrong the toolbar shows "All clear".
    /// </summary>
    private void UpdateSummary(DashboardSnapshot snapshot)
    {
        var attention = DashboardGlance.Attention(snapshot.Providers, snapshot.GeneratedAtUtc);
        if (!_attention.SequenceEqual(attention))
        {
            _attention = attention;
            AttentionRepeater.ItemsSource = attention.ToList();
        }
        DashboardFormat.SetVisible(AttentionCard, attention.Count > 0);
        DashboardFormat.SetVisible(AllClear, DashboardGlance.IsAllClear(snapshot.Providers, snapshot.GeneratedAtUtc) && snapshot.Summary.LastRefreshUtc.HasValue);

        var hidden = HiddenCards();
        var allowances = _view.ShowAllowances
            ? AllowanceRanking.Rank(snapshot.Providers.Where(p => !hidden.Contains(p.Id)), snapshot.GeneratedAtUtc) : [];
        // One allowance has nothing to be compared with: its card already says it all
        var showAllowances = allowances.Count > 1;
        if (showAllowances) Allowances.Update(allowances, snapshot.GeneratedAtUtc);
        var showSpend = _view.ShowSpend && snapshot.Summary.CostAvailable && DashboardGlance.ShowCombinedSpend(snapshot.Providers);
        if (showSpend) Spend.Update(snapshot, _view);
        DashboardFormat.SetVisible(Allowances, showAllowances);
        DashboardFormat.SetVisible(Spend, showSpend);
        DashboardFormat.SetVisible(TopGrid, showAllowances || showSpend);
        ArrangeTop();
    }

    /// <summary>Under this width the two top cards stack.</summary>
    private const double TopSideBySideWidth = 960;
    /// <summary>Under this width the cost period moves under the toolbar.</summary>
    private const double OneToolbarRowWidth = 1010;

    /// <summary>Two thirds for the allowances and one for the spend, in line with three provider columns below; stacked when narrow.</summary>
    private void ArrangeTop()
    {
        var both = Allowances.Visibility == Visibility.Visible && Spend.Visibility == Visibility.Visible;
        var beside = both && MainScroll.ActualWidth >= TopSideBySideWidth;
        SetCell(Allowances, 0, 0, beside ? 2 : 3);
        SetCell(Spend, both && !beside ? 1 : 0, beside ? 2 : 0, beside ? 1 : 3);
        // The gap belongs to the second row, which is empty when the cards sit side by side
        var gap = new Thickness(0, both && !beside ? 16 : 0, 0, 0);
        if (Spend.Margin != gap) Spend.Margin = gap;

        var wide = ActualWidth >= OneToolbarRowWidth;
        SetCell(RangePanel, wide ? 0 : 1, wide ? 1 : 0, wide ? 1 : 3);
        SetCell(GraphToggles, wide ? 0 : 1, wide ? 2 : 0, wide ? 1 : 3);
        var align = wide ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        if (GraphToggles.HorizontalAlignment != align) GraphToggles.HorizontalAlignment = align;

        static void SetCell(FrameworkElement element, int row, int column, int span)
        {
            if (Grid.GetRow(element) != row) Grid.SetRow(element, row);
            if (Grid.GetColumn(element) != column) Grid.SetColumn(element, column);
            if (Grid.GetColumnSpan(element) != span) Grid.SetColumnSpan(element, span);
        }
    }

    private void UpdateDiagnosticsSummary(DashboardDiagnostics d)
    {
        var version = string.IsNullOrWhiteSpace(d.AppVersion) ? null : d.AppVersion.Split('+')[0];
        var failed = d.RecentRefreshes.Count(r => !r.Success);
        var parts = new List<string?>
        {
            version != null ? $"v{version}" : null,
            d.CliAvailable switch { true => $"CLI {DashboardFormat.Unknown(d.CliVersion)}", false => "CLI not found in WSL", _ => null },
            DashboardFormat.Plural(d.RecentRefreshes.Count, "refresh", "refreshes") + (failed > 0 ? $" ({failed} failed)" : string.Empty),
            DashboardFormat.Plural(d.RecentAlerts.Count, "alert")
        };
        var text = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        if (!string.Equals(DiagnosticsSummary.Text, text, StringComparison.Ordinal))
            DiagnosticsSummary.Text = text;
    }

    /// <summary>Cards the owner hid: they get no panel at all (nothing to draw or keep up to date).</summary>
    private HashSet<string> HiddenCards() =>
        new((_view.Cards ?? []).Where(c => c is { Hidden: true }).Select(c => c.Id), StringComparer.OrdinalIgnoreCase);

    private void UpdateProviders(IReadOnlyList<DashboardProvider> providers)
    {
        var hidden = HiddenCards();
        var ids = providers.Select(p => p.Id).Where(id => !hidden.Contains(id)).ToList();

        foreach (var stale in _panels.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            if (_panels.Remove(stale, out var stalePanel)) RemovePanel(stalePanel);
        }
        foreach (var provider in providers)
        {
            if (hidden.Contains(provider.Id)) continue;
            if (!_panels.TryGetValue(provider.Id, out var panel))
            {
                panel = new DashboardProviderPanel { VerticalAlignment = VerticalAlignment.Top };
                panel.DragHandle.CardId = provider.Id;
                _drag.Attach(panel.DragHandle);
                panel.RetryRequested += OnRetryRequested;
                _panels[provider.Id] = panel;
            }
            if (panel.CurrentData != null && DashboardContent.ProviderPanelStaticEquals(panel.CurrentData, provider))
                panel.ApplyClockTick(provider);
            else
                panel.Data = provider;
        }

        DashboardFormat.SetVisible(EmptyPanel, _panels.Count == 0);
        DashboardFormat.SetText(EmptyTitle, providers.Count == 0 ? "No providers to show" : "Every card is hidden");
        DashboardFormat.SetText(EmptyHint, providers.Count == 0 ? "Turn providers on in Settings." : "Use the Arrange cards button above to bring them back.");
        Arrange(force: false);
    }

    private void RemovePanel(DashboardProviderPanel panel)
    {
        _drag.Detach(panel.DragHandle);
        panel.RetryRequested -= OnRetryRequested;
        panel.Cleanup();
    }

    private void OnScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            ArrangeTop();
            Arrange(force: false);
            ArrangeGraphs();
        }
        catch (Exception ex) { App.LogHandled("Dashboard layout update failed", ex); }
    }

    /// <summary>One toggle per card in the section header, one chart card for each whose graphs are on. A hidden card has neither, nor has a DeepSeek route: no history is kept of its estimates.</summary>
    private void UpdateGraphs(IReadOnlyList<DashboardProvider> all)
    {
        var hidden = HiddenCards();
        // In the order the cards are on screen
        var order = _drawn.SelectMany(c => c).ToList();
        var providers = !_view.ShowGraphs ? [] : all.Where(p => !hidden.Contains(p.Id) && !DeepSeekReadings.IsDeepSeek(p.Id)).OrderBy(p => order.IndexOf(p.Id)).ToList();
        var ids = providers.Select(p => p.Id).ToList();
        foreach (var stale in _graphCards.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            if (_graphCards.Remove(stale, out var staleCard)) staleCard.Cleanup();
        }
        foreach (var stale in _graphToggles.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            if (_graphToggles.Remove(stale, out var staleToggle)) staleToggle.Click -= OnGraphToggleClicked;
        }

        foreach (var provider in providers)
        {
            if (!_graphToggles.TryGetValue(provider.Id, out var toggle))
            {
                // A check box per provider, not an accent-filled toggle button: the name stays in primary text on the
                // page background in both themes, only the small box takes the accent colour, and on or off reads from
                // the check mark rather than from colour. Text centred on the 32 DIP box row so nothing is clipped.
                toggle = new CheckBox
                {
                    Tag = provider.Id, MinWidth = 0, FontSize = 13, Padding = new Thickness(8, 0, 0, 0),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                toggle.Click += OnGraphToggleClicked;
                _graphToggles[provider.Id] = toggle;
            }
            var shown = !_hiddenGraphs.Contains(provider.Id);
            var tip = shown ? $"Hide {provider.DisplayName} graphs" : $"Show {provider.DisplayName} graphs";
            // The tooltip is compared too: a click flips IsChecked before this runs, so it alone cannot tell the tip is stale
            if (!string.Equals(toggle.Content as string, provider.DisplayName, StringComparison.Ordinal) || toggle.IsChecked != shown ||
                !string.Equals(ToolTipService.GetToolTip(toggle) as string, tip, StringComparison.Ordinal))
            {
                toggle.Content = provider.DisplayName;
                if (toggle.IsChecked != shown) toggle.IsChecked = shown;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, $"{provider.DisplayName} graphs");
                ToolTipService.SetToolTip(toggle, tip);
            }

            if (shown)
            {
                if (!_graphCards.TryGetValue(provider.Id, out var card))
                {
                    card = new DashboardGraphCard { VerticalAlignment = VerticalAlignment.Top };
                    _graphCards[provider.Id] = card;
                }
                if (!DashboardContent.GraphProviderEquals(card.Data, provider)) card.Data = provider;
            }
            else if (_graphCards.Remove(provider.Id, out var hiddenCard))
            {
                hiddenCard.Cleanup();
            }
        }

        var wanted = providers.Select(p => _graphToggles[p.Id]).ToList();
        if (!GraphToggles.Children.SequenceEqual(wanted))
        {
            GraphToggles.Children.Clear();
            foreach (var toggle in wanted) GraphToggles.Children.Add(toggle);
        }

        GraphsSection.Visibility = providers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GraphsHiddenNote.Visibility = providers.Count > 0 && _graphCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ArrangeGraphs();
    }

    private void ArrangeGraphs()
    {
        // The cards' own columns, so a provider's charts sit under its card; a column without charts keeps its place
        var columns = _drawn.Select(c => c.Where(_graphCards.ContainsKey).ToList()).ToList();
        var key = string.Join('/', columns.Select(c => string.Join('|', c)));
        if (key == _graphsArranged) return;
        _graphsArranged = key;

        foreach (var card in _graphCards.Values) if (card.Parent is Panel parent) parent.Children.Remove(card);
        GraphsGrid.Children.Clear();
        GraphsGrid.ColumnDefinitions.Clear();
        if (_graphCards.Count == 0) return;
        for (var c = 0; c < columns.Count; c++)
        {
            GraphsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (columns[c].Count == 0) continue;
            var stack = new StackPanel { Spacing = ColumnGap, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(stack, c);
            foreach (var id in columns[c]) stack.Children.Add(_graphCards[id]);
            GraphsGrid.Children.Add(stack);
        }
    }

    private void OnGraphToggleClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not ToggleButton { Tag: string id } toggle) return;
            var visible = toggle.IsChecked == true;
            if (visible) _hiddenGraphs.Remove(id); else _hiddenGraphs.Add(id);
            if (_snapshot != null) UpdateGraphs(_snapshot.Providers);
            GraphVisibilityChanged?.Invoke(this, new GraphVisibilityChange(id, visible));
        }
        catch (Exception ex) { App.LogHandled("Dashboard graphs toggle failed", ex); }
    }

    private void OnAttentionClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: string id }) ScrollToCard(id);
        }
        catch (Exception ex) { App.LogHandled("Dashboard scroll to provider failed", ex); }
    }

    private void OnAllowanceOpened(object? sender, string id) => ScrollToCard(id);

    /// <summary>Brings a card to the top; a hidden one is found in the arranging view, where it can be shown again.</summary>
    private void ScrollToCard(string id)
    {
        if (_panels.TryGetValue(id, out var panel))
            panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0, VerticalOffset = -8 });
        else SetArranging(true);
    }

    /// <summary>
    /// Lays the provider panels out in the owner's columns (by default one per provider: Claude, Codex, Gemini, each with
    /// its accounts stacked), so the tops of the panels form the comparison row. When fewer columns fit, whole columns
    /// move together into the shortest drawn column (DashboardLayoutPlanner.Fit). Re-arranged only when the arrangement or
    /// the number of columns that fit changes: opening a panel's details never moves anything under the pointer.
    /// </summary>
    private void Arrange(bool force)
    {
        // Not under a pointer that is carrying a card; the drop arranges again
        if (_drag.IsActive) return;
        var ids = (_snapshot?.Providers.Select(p => p.Id) ?? _panels.Keys).ToList();
        var layout = DashboardLayoutPlanner.Columns(_view, ids);
        var shownColumns = layout.Count(c => c.Any(slot => !slot.Hidden && _panels.ContainsKey(slot.Id)));
        var available = Math.Max(0, MainScroll.ActualWidth - 12);   // the content's right margin
        var fit = ColumnLayoutMath.Columns(available, MinPanelWidth, ColumnGap, Math.Max(1, shownColumns));
        var key = $"{fit}#{string.Join('/', layout.Select(c => string.Join('|', c.Where(slot => _panels.ContainsKey(slot.Id)).Select(slot => slot.Id))))}";
        if (!force && key == _arrangedKey) return;
        _arrangedKey = key;

        var drawn = DashboardLayoutPlanner.Fit(
            layout.Select(c => (IReadOnlyList<DashboardCardSlot>)c.Where(slot => _panels.ContainsKey(slot.Id)).ToList()).ToList(),
            fit, id => _panels.TryGetValue(id, out var panel) ? EstimateHeight(panel.CurrentData) : 0);
        _drawn = drawn;
        // Release the panels from their previous column before re-parenting them
        foreach (var stack in _columnStacks) stack.Children.Clear();
        _columnStacks.Clear();
        ProvidersGrid.Children.Clear();
        ProvidersGrid.ColumnDefinitions.Clear();
        for (var c = 0; c < drawn.Count; c++)
        {
            ProvidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stack = new StackPanel { Spacing = ColumnGap, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(stack, c);
            _columnStacks.Add(stack);
            ProvidersGrid.Children.Add(stack);
            foreach (var id in drawn[c]) stack.Children.Add(_panels[id]);
        }
    }

    /// <summary>A rough collapsed height for balancing columns (real heights aren't known before layout).</summary>
    private static double EstimateHeight(DashboardProvider? provider) =>
        provider == null ? 0
            : 115 + provider.Windows.Count * 40 + (provider.Windows.Any(w => w.Counted != null && !w.UsedPercentKnown) ? 20 : 0)
              + (DashboardGlance.IsSignedOut(provider) || !string.IsNullOrWhiteSpace(provider.Error) ? 56 : 0)
              + (DashboardFormat.HasIncident(provider) ? 64 : 0)
              + (provider.Credits != null ? 30 : 0)
              + (provider.SpendLimit != null ? 62 : 0)
              + 18 * (provider.BankedResets?.Items.Select(r => r.Kind).Distinct().Count() ?? 0)
              + (provider.Week != null ? 28 : 0)
              + (provider.Cost != null ? 97 : 0)
              + ApiSectionHeight(provider.ApiCredits)
              + GeminiApiSectionHeight(provider.GeminiApi);

    /// <summary>The Claude API credits section: about 140 plus a row per rendered contributor when Ok, a line otherwise, nothing without a key.</summary>
    private static double ApiSectionHeight(ApiCreditsInfo? api) => api == null ? 0
        : api.State == ApiCreditsState.NoKey ? 0
        : api.State != ApiCreditsState.Ok ? 70
        : 140 + 28 * DashboardProviderPanel.ApiUseRowCount(api);

    /// <summary>The Gemini API spend section: nothing without a log, a line when unreadable, else about 130 plus a row per model and a line per route.</summary>
    private static double GeminiApiSectionHeight(GeminiApiSpendInfo? gemini) => gemini == null ? 0
        : gemini.State == GeminiApiSpendState.NoLog ? 0
        : gemini.State != GeminiApiSpendState.Ok ? 70
        : 130 + 28 * DashboardProviderPanel.GeminiUseRowCount(gemini) + 22 * DashboardProviderPanel.GeminiRouteLineCount(gemini);

    // ---- Cost period ----

    private void SelectRange(int days)
    {
        var item = RangeBar.Items.FirstOrDefault(i => i.Tag is int d && d == days) ?? RangeBar.Items.FirstOrDefault(i =>
            i.Tag is int d && d == DashboardViewSettings.DefaultRangeDays);
        if (item == null || ReferenceEquals(RangeBar.SelectedItem, item)) return;
        _syncingRange = true;
        try { RangeBar.SelectedItem = item; }
        finally { _syncingRange = false; }
    }

    private void OnRangeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_disposed || _syncingRange) return;
        try
        {
            if (sender.SelectedItem is not { Tag: int days }) return;
            if (_view.CostRangeDays == days) return;
            _view.CostRangeDays = days;
            ViewChanged?.Invoke(this, true);
        }
        catch (Exception ex) { App.LogHandled("Dashboard cost period change failed", ex); }
    }

    private void SelectGraphs()
    {
        var item = GraphsBar.Items[_view.GraphsByDay ? 1 : 0];
        if (ReferenceEquals(GraphsBar.SelectedItem, item)) return;
        _syncingRange = true;
        try { GraphsBar.SelectedItem = item; }
        finally { _syncingRange = false; }
    }

    /// <summary>The days are only worked out while they are shown, so switching takes a new snapshot like the cost period does.</summary>
    private void OnGraphsBarChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_disposed || _syncingRange) return;
        try
        {
            var byDay = sender.Items.IndexOf(sender.SelectedItem) == 1;
            if (_view.GraphsByDay == byDay) return;
            _view.GraphsByDay = byDay;
            ViewChanged?.Invoke(this, true);
        }
        catch (Exception ex) { App.LogHandled("Dashboard graphs view change failed", ex); }
    }

    private void OnSpendViewChanged(object? sender, EventArgs e) => ViewChanged?.Invoke(this, false);

    // ---- Arranging ----

    private void OnArrangeClicked(object sender, RoutedEventArgs e) => SetArranging(ArrangeToggle.IsChecked == true);

    /// <summary>Opens the arranging view in place of the dashboard's content, or closes it and shows the result.</summary>
    private void SetArranging(bool on)
    {
        if (_disposed) return;
        try
        {
            if (ArrangeToggle.IsChecked != on) ArrangeToggle.IsChecked = on;
            if (on == (_arrange != null)) return;
            _drag.Cancel();
            if (on)
            {
                _arrange = new ArrangeView(_drag);
                _arrange.LayoutChanged += OnLayoutChanged;
                _arrange.DoneRequested += OnArrangeDone;
                _arrange.Update(_view, _snapshot?.Providers ?? []);
                ArrangeHost.Child = _arrange;
            }
            else CloseArrangeView();
            DashboardFormat.SetVisible(ArrangeHost, on);
            DashboardFormat.SetVisible(ContentStack, !on);
            MainScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex) { App.LogHandled("Dashboard arrange toggle failed", ex); }
    }

    private void CloseArrangeView()
    {
        if (_arrange is not { } view) return;
        _arrange = null;
        ArrangeHost.Child = null;
        view.LayoutChanged -= OnLayoutChanged;
        view.DoneRequested -= OnArrangeDone;
        view.Cleanup();
    }

    private void OnArrangeDone(object? sender, EventArgs e) => SetArranging(false);

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        try { ApplyLayoutChange(); }
        catch (Exception ex) { App.LogHandled("Dashboard layout change failed", ex); }
    }

    /// <summary>Escape: cancels a drag, else leaves the arranging view. False when there was neither.</summary>
    public bool HandleEscape()
    {
        if (_disposed) return false;
        if (_drag.Cancel()) return true;
        if (_arrange == null) return false;
        SetArranging(false);
        return true;
    }

    /// <summary>The drawn columns as the drag sees them. In a narrow window they hold several layout columns; a card is then placed beside its neighbour.</summary>
    private IReadOnlyList<DragSurface> CardSurfaces() => _columnStacks.Select((stack, c) =>
        new DragSurface(stack, 0, _drawn[c].Select(id => (id, (FrameworkElement)_panels[id])).ToList())).ToList();

    private void OnCardDropped(string id, DropSpot? spot)
    {
        if (_disposed) return;
        try
        {
            var ids = _snapshot?.Providers.Select(p => p.Id).ToList() ?? [];
            var moved = spot is { } to && (to.AnchorId is { } anchor
                ? DashboardLayoutPlanner.MoveBeside(_view, ids, id, anchor, to.Below)
                // Only the arranging view has empty columns, and its columns are the layout's own
                : DashboardLayoutPlanner.Move(_view, ids, id, to.Column, 0));
            if (moved) ApplyLayoutChange();
            // A refresh that landed during the drag left the arrangement alone: catch up now
            else Arrange(force: false);
            _arrange?.Update(_view, _snapshot?.Providers ?? []);
        }
        catch (Exception ex) { App.LogHandled("Dashboard card drop failed", ex); }
    }

    /// <summary>After an arrangement change: panels (a shown card needs its panel back), columns, graphs and the top; then save.</summary>
    private void ApplyLayoutChange()
    {
        if (_snapshot != null)
        {
            UpdateProviders(_snapshot.Providers);
            UpdateSummary(_snapshot);
            UpdateGraphs(_snapshot.Providers);
        }
        ViewChanged?.Invoke(this, false);
    }

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void OnRetryRequested(object? sender, EventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void OnSettingsClicked(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnTopmostClicked(object sender, RoutedEventArgs e) => TopmostChanged?.Invoke(this, TopmostToggle.IsChecked == true);
    private void OnFullScreenClicked(object sender, RoutedEventArgs e) => FullScreenChanged?.Invoke(this, FullScreenToggle.IsChecked == true);
}
