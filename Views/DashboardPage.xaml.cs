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
/// The dashboard's content: toolbar, an optional summary (cross-provider problems and spend), one panel per provider
/// side by side, and diagnostics in an expander. It only draws a <see cref="DashboardSnapshot"/>; fetching and timers
/// live in <see cref="DashboardAppWindow"/>.
/// </summary>
public sealed partial class DashboardPage : Page
{
    /// <summary>Three panels fit side by side at the default 1350 DIP window (content about 1290 wide).</summary>
    private const double MinPanelWidth = 380;
    private const double ColumnGap = 16;

    private readonly Dictionary<string, DashboardProviderPanel> _panels = new();
    private readonly List<StackPanel> _columnStacks = new();
    private readonly Dictionary<string, DashboardGraphCard> _graphCards = new();
    private readonly Dictionary<string, ToggleButton> _graphToggles = new();
    private readonly HashSet<string> _hiddenGraphs = new(StringComparer.OrdinalIgnoreCase);
    private string _graphsArranged = string.Empty;
    private DashboardSnapshot? _snapshot;
    private IReadOnlyList<AttentionItem> _attention = [];
    private DashboardDiagnostics? _pendingDiagnostics;
    private string _summaryLayout = string.Empty;
    private string _arrangedKey = string.Empty;
    private bool _disposed;
    private bool? _isBusy;
    /// <summary>The owner's arrangement and cost period: the live settings object, changed here and saved by the window.</summary>
    private DashboardViewSettings _view = new();
    private bool _arranging;
    private string _tilesKey = string.Empty;
    private string? _dragId;
    private bool _syncingControls;
    private readonly List<HeadroomRow> _headroomRows = [];
    private string _shareKey = string.Empty;

    public event EventHandler? RefreshRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler<bool>? TopmostChanged;
    public event EventHandler<bool>? FullScreenChanged;
    public event EventHandler<GraphVisibilityChange>? GraphVisibilityChanged;
    /// <summary>The arrangement or the cost period changed (true: the period, so the figures need a new snapshot); the window saves it.</summary>
    public event EventHandler<bool>? ViewChanged;

    public DashboardSnapshot? CurrentSnapshot => _snapshot;

    public DashboardPage()
    {
        InitializeComponent();
        foreach (var days in DashboardViewSettings.RangeChoices)
        {
            var item = new SelectorBarItem { Text = DashboardInsights.RangeShortLabel(days), Tag = days };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"Costs: {DashboardInsights.RangeLabel(days).ToLowerInvariant()}");
            RangeBar.Items.Add(item);
        }
        for (var c = 1; c <= DashboardViewSettings.MaxColumns; c++) ColumnsBox.Items.Add(c);
        SelectRange(_view.CostRangeDays);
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
        ArrangeToggle.Click -= OnArrangeClicked;
        ColumnsBox.SelectionChanged -= OnColumnsSelectionChanged;
        ResetLayoutButton.Click -= OnResetLayoutClicked;
        DoneArrangingButton.Click -= OnArrangeDoneClicked;
        ClearArrangeTiles();
        _headroomRows.Clear();
        HeadroomRows.Children.Clear();
        SpendShareBar.Children.Clear();
        SpendShareBar.ColumnDefinitions.Clear();

        SetBusy(false);
        AttentionRepeater.ElementPrepared -= OnAttentionElementPrepared;
        AttentionRepeater.ElementClearing -= OnAttentionElementClearing;
        DetachAttentionClicks(AttentionRepeater);
        // Clearing ItemsSource releases the items. Never set ItemTemplate to null: ItemsRepeater rejects it
        // (E_INVALIDARG), and the throw skipped the rest of this cleanup.
        AttentionRepeater.ItemsSource = null;
        AttentionPanel.Children.Clear();
        SummaryGrid.Children.Clear();
        SummaryCard.Child = null;
        _attention = [];
        _snapshot = null;

        foreach (var panel in _panels.Values) panel.Cleanup();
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
        GraphsGrid.RowDefinitions.Clear();

        DiagnosticsExpander.Expanding -= OnDiagnosticsExpanding;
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
        if (_arranging) BuildArrangeTiles(force: false);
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
    /// The toolbar's "Updated ... · next refresh ... · every ..." line. It is redrawn by the dashboard window's 30-second
    /// clock (a fresh snapshot each tick, stopped while the window is minimised or closed), so the relative times tick.
    /// Each part keeps its words together (non-breaking spaces): in a narrow window the line wraps at a separator onto a
    /// second line, and only beyond two lines is the end trimmed, with the whole line in the tooltip.
    /// </summary>
    private void UpdateSubtitle(DashboardSummary summary)
    {
        var parts = new List<string>(3);
        if (summary.LastRefreshUtc is { } last)
        {
            parts.Add($"Updated {DashboardFormat.LocalTime(last)} ({DashboardFormat.Ago(last)})");
            if (summary.NextRefreshUtc.HasValue) parts.Add($"next refresh {DashboardFormat.In(summary.NextRefreshUtc)}");
            // "faster while Claude is in use" replaces the interval while the per-provider schedule speeds a provider up.
            // Claude alone at a 1-minute interval is held to its floor: that is its interval, not an idle back-off.
            var every = Math.Max(summary.RefreshIntervalSeconds, summary.MinimumRefreshIntervalSeconds);
            parts.Add(RefreshCadence.Caption(summary.FasterWhileInUse, summary.FasterNearLimit) ??
                (summary.EffectiveRefreshIntervalSeconds > every
                    ? $"every {DashboardFormat.Seconds(summary.EffectiveRefreshIntervalSeconds)} while usage is idle"
                    : $"every {DashboardFormat.Seconds(every)}"));
        }
        else parts.Add("Waiting for the first refresh…");
        var full = string.Join(" · ", parts);
        if (SubtitleText.Text.Length > 0 && string.Equals(ToolTipService.GetToolTip(SubtitleText) as string, full, StringComparison.Ordinal)) return;
        // Non-breaking inside a part and before each dot, a normal space after it: lines break only after "·"
        SubtitleText.Text = string.Join(NoBreakSpace + "· ", parts.Select(p => p.Replace(' ', NoBreakSpace)));
        ToolTipService.SetToolTip(SubtitleText, full);
    }

    private const char NoBreakSpace = ' ';

    /// <summary>
    /// The summary card: what needs attention across providers (each entry scrolls to its provider), which account has the
    /// most room right now and, when two or more providers report cost, the combined spend over the owner's period and
    /// where it went. With nothing to say the card collapses and the toolbar shows "All clear".
    /// </summary>
    private void UpdateSummary(DashboardSnapshot snapshot)
    {
        var attention = DashboardGlance.Attention(snapshot.Providers);
        if (!_attention.SequenceEqual(attention))
        {
            _attention = attention;
            AttentionRepeater.ItemsSource = attention.ToList();
        }

        var headroom = UpdateHeadroom(snapshot);
        var spend = snapshot.Summary.CostAvailable && DashboardGlance.ShowCombinedSpend(snapshot.Providers);
        if (spend) UpdateSpend(snapshot);

        var attentionVis = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (AttentionPanel.Visibility != attentionVis) AttentionPanel.Visibility = attentionVis;
        var headroomVis = headroom ? Visibility.Visible : Visibility.Collapsed;
        if (HeadroomPanel.Visibility != headroomVis) HeadroomPanel.Visibility = headroomVis;
        var spendVis = spend ? Visibility.Visible : Visibility.Collapsed;
        if (SpendPanel.Visibility != spendVis) SpendPanel.Visibility = spendVis;
        var cardVis = attention.Count > 0 || headroom || spend ? Visibility.Visible : Visibility.Collapsed;
        if (SummaryCard.Visibility != cardVis) SummaryCard.Visibility = cardVis;
        var allClearVis = attention.Count == 0 && snapshot.Providers.Count > 0 && snapshot.Summary.LastRefreshUtc.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
        if (AllClear.Visibility != allClearVis) AllClear.Visibility = allClearVis;
        ArrangeSummary();
    }

    /// <summary>The combined spend over the period, how it compares with the period before, and each provider's share.</summary>
    private void UpdateSpend(DashboardSnapshot snapshot)
    {
        var s = snapshot.Summary;
        SetText(SpendTotal, DashboardFormat.Money(s.TotalCostRange, s.CostCurrency));
        SetText(SpendPeriod, s.CostRangeDays <= 1 ? " today" : $" last {s.CostRangeDays} days");
        var detail = new List<string>(3);
        if (DashboardInsights.TrendText(s.TotalCostRange, s.TotalCostPreviousRange, s.CostRangeDays) is { } trend) detail.Add(trend);
        detail.Add($"{DashboardFormat.Tokens(s.TotalTokensRange)} tokens");
        if (s.CostRangeDays > 1) detail.Add($"{DashboardFormat.Money(s.TotalCostToday, s.CostCurrency)} today");
        SetText(SpendDetail, string.Join(" · ", detail));

        var shares = DashboardInsights.SpendShares(snapshot.Providers);
        var key = string.Join('|', shares.Select(x => $"{x.ProviderId}:{x.Percent:0.0}"));
        if (key == _shareKey) return;
        _shareKey = key;
        SpendShareBar.Children.Clear();
        SpendShareBar.ColumnDefinitions.Clear();
        for (var i = 0; i < shares.Count; i++)
        {
            // A sliver still shows: every provider with spend keeps at least a few pixels
            SpendShareBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1.5, shares[i].Percent), GridUnitType.Star) });
            var segment = new Border { Background = ShareBrush(shares[i].ProviderId) };
            ToolTipService.SetToolTip(segment, $"{shares[i].Name}: {DashboardFormat.Money(shares[i].Cost, s.CostCurrency)} ({shares[i].Percent:0}%)");
            Grid.SetColumn(segment, i);
            SpendShareBar.Children.Add(segment);
        }
        SpendShareBar.Visibility = shares.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        SetText(SpendShareText, string.Join(" · ", shares.Select(x => $"{x.Name} {x.Percent:0}%")));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SpendShareBar,
            "Spend by provider: " + string.Join(", ", shares.Select(x => $"{x.Name} {x.Percent:0}%")));
    }

    private static readonly Dictionary<string, SolidColorBrush> ShareBrushes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each provider's own colour: Anthropic orange, OpenAI green, Google blue.</summary>
    private static SolidColorBrush ShareBrush(string providerId)
    {
        var provider = DashboardLayoutPlanner.BaseProvider(providerId);
        if (ShareBrushes.TryGetValue(provider, out var brush)) return brush;
        var color = provider switch
        {
            "claude" => Windows.UI.Color.FromArgb(255, 0xD9, 0x77, 0x57),
            "codex" => Windows.UI.Color.FromArgb(255, 0x10, 0xA3, 0x7F),
            "gemini" => Windows.UI.Color.FromArgb(255, 0x42, 0x85, 0xF4),
            _ => Windows.UI.Color.FromArgb(255, 0x9C, 0xA3, 0xAF)
        };
        return ShareBrushes[provider] = new SolidColorBrush(color);
    }

    /// <summary>
    /// "Room left now": every shown account by its tightest window, most room first, so the next account to use reads off
    /// the top. Only with two or more accounts (one account's card already says it). Rows are reused in place.
    /// </summary>
    private bool UpdateHeadroom(DashboardSnapshot snapshot)
    {
        var hidden = HiddenCards();
        var entries = DashboardInsights.Headroom(snapshot.Providers.Where(p => !hidden.Contains(p.Id)).ToList(), snapshot.GeneratedAtUtc);
        if (entries.Count < 2)
        {
            return false;
        }
        while (_headroomRows.Count < entries.Count)
        {
            var row = new HeadroomRow();
            _headroomRows.Add(row);
            HeadroomRows.Children.Add(row.Root);
        }
        for (var i = 0; i < _headroomRows.Count; i++)
        {
            var row = _headroomRows[i];
            if (i >= entries.Count)
            {
                if (row.Root.Visibility != Visibility.Collapsed) row.Root.Visibility = Visibility.Collapsed;
                continue;
            }
            if (row.Root.Visibility != Visibility.Visible) row.Root.Visibility = Visibility.Visible;
            row.Apply(entries[i], snapshot.GeneratedAtUtc);
        }
        return true;
    }

    private static void SetText(TextBlock block, string text)
    {
        if (!string.Equals(block.Text, text, StringComparison.Ordinal)) block.Text = text;
    }

    private static void SetText(Microsoft.UI.Xaml.Documents.Run run, string text)
    {
        if (!string.Equals(run.Text, text, StringComparison.Ordinal)) run.Text = text;
    }

    /// <summary>Narrowest a summary section gets before the sections stack.</summary>
    private const double SummarySectionMinWidth = 300;

    /// <summary>The summary's sections (attention, room left, spend) side by side as far as they fit, the rest below.</summary>
    private void ArrangeSummary()
    {
        var sections = new FrameworkElement[] { AttentionPanel, HeadroomPanel, SpendPanel }
            .Where(e => e.Visibility == Visibility.Visible).ToList();
        var width = Math.Max(0, MainScroll.ActualWidth - 52);
        var perRow = Math.Clamp((int)Math.Floor((width + SummaryGrid.ColumnSpacing) / (SummarySectionMinWidth + SummaryGrid.ColumnSpacing)),
            1, Math.Max(1, sections.Count));
        var key = $"{perRow}|{string.Join(',', sections.Select(e => e.Name))}";
        if (string.Equals(_summaryLayout, key, StringComparison.Ordinal)) return;
        _summaryLayout = key;
        SummaryGrid.ColumnDefinitions.Clear();
        SummaryGrid.RowDefinitions.Clear();
        for (var c = 0; c < perRow; c++)
        {
            // The spend block keeps its natural width when it shares a row; the lists take the rest
            var spendColumn = sections.Count > 1 && c == perRow - 1 && sections.IndexOf(SpendPanel) % perRow == c;
            SummaryGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = spendColumn ? GridLength.Auto : new GridLength(1, GridUnitType.Star)
            });
        }
        var rows = (sections.Count + perRow - 1) / perRow;
        for (var r = 0; r < Math.Max(1, rows); r++) SummaryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < sections.Count; i++)
        {
            var lastInRow = i == sections.Count - 1;
            Grid.SetRow(sections[i], i / perRow);
            Grid.SetColumn(sections[i], i % perRow);
            Grid.SetColumnSpan(sections[i], lastInRow ? perRow - i % perRow : 1);
        }
    }

    private void UpdateDiagnosticsSummary(DashboardDiagnostics d)
    {
        var version = string.IsNullOrWhiteSpace(d.AppVersion) ? null : d.AppVersion.Split('+')[0];
        var failed = d.RecentRefreshes.Count(r => !r.Success);
        var parts = new List<string?>
        {
            version != null ? $"App {version}" : null,
            d.CliAvailable switch { true => $"CLI {DashboardFormat.Unknown(d.CliVersion)}", false => "CLI not found in WSL", _ => null },
            d.RecentRefreshes.Count == 0 ? "no refreshes logged yet"
                : DashboardFormat.Plural(d.RecentRefreshes.Count, "refresh", "refreshes") + " logged" + (failed > 0 ? $" ({failed} failed)" : string.Empty),
            d.RecentAlerts.Count == 0 ? "no alerts this session" : DashboardFormat.Plural(d.RecentAlerts.Count, "alert") + " this session",
            "system, settings in effect, history store, refresh log"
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
            if (_panels.Remove(stale, out var stalePanel)) stalePanel.Cleanup();
        }
        foreach (var provider in providers)
        {
            if (hidden.Contains(provider.Id)) continue;
            if (!_panels.TryGetValue(provider.Id, out var panel))
            {
                panel = new DashboardProviderPanel { VerticalAlignment = VerticalAlignment.Top };
                _panels[provider.Id] = panel;
            }
            if (panel.CurrentData != null && DashboardContent.ProviderPanelStaticEquals(panel.CurrentData, provider))
                panel.ApplyClockTick(provider);
            else
                panel.Data = provider;
        }

        EmptyPanel.Visibility = providers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Arrange(force: false);
    }

    private void OnScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            ArrangeSummary();
            Arrange(force: false);
            ArrangeGraphs();
        }
        catch (Exception ex) { App.LogHandled("Dashboard layout update failed", ex); }
    }

    /// <summary>One toggle per provider in the section header, one chart card per provider whose graphs are on.</summary>
    private void UpdateGraphs(IReadOnlyList<DashboardProvider> providers)
    {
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
        ArrangeGraphs(providers);
    }

    private void ArrangeGraphs(IReadOnlyList<DashboardProvider>? providers = null)
    {
        providers ??= _snapshot?.Providers;
        if (providers == null) return;
        var order = providers.Where(p => _graphCards.ContainsKey(p.Id)).Select(p => p.Id).ToList();
        var available = Math.Max(0, MainScroll.ActualWidth - 12);
        // Sized by all providers, not just the visible ones, so one card left on does not stretch across the window
        var columns = Math.Clamp((int)Math.Floor((available + ColumnGap) / (MinPanelWidth + ColumnGap)), 1, Math.Max(1, providers.Count));
        var key = $"{columns}|{string.Join('|', order)}";
        if (key == _graphsArranged) return;
        _graphsArranged = key;

        foreach (var card in _graphCards.Values) if (card.Parent is Panel parent) parent.Children.Remove(card);
        GraphsGrid.Children.Clear();
        GraphsGrid.ColumnDefinitions.Clear();
        GraphsGrid.RowDefinitions.Clear();
        for (var c = 0; c < columns; c++) GraphsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < (order.Count + columns - 1) / columns; r++) GraphsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < order.Count; i++)
        {
            var card = _graphCards[order[i]];
            Grid.SetColumn(card, i % columns);
            Grid.SetRow(card, i / columns);
            GraphsGrid.Children.Add(card);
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
            if (sender is FrameworkElement { Tag: string id } && _panels.TryGetValue(id, out var panel))
                panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0, VerticalOffset = -8 });
        }
        catch (Exception ex) { App.LogHandled("Dashboard scroll to provider failed", ex); }
    }

    /// <summary>
    /// Lays the provider panels out in the owner's columns (by default one per provider: Claude, Codex, Gemini, each with
    /// its accounts stacked), so the tops of the panels form the comparison row. When fewer columns fit, whole columns
    /// move together into the shortest drawn column (DashboardLayoutPlanner.Fit). Re-arranged only when the arrangement or
    /// the number of columns that fit changes: opening a panel's details never moves anything under the pointer.
    /// </summary>
    private void Arrange(bool force)
    {
        var ids = (_snapshot?.Providers.Select(p => p.Id) ?? _panels.Keys).ToList();
        var layout = DashboardLayoutPlanner.Columns(_view, ids);
        var shownColumns = layout.Count(c => c.Any(slot => !slot.Hidden && _panels.ContainsKey(slot.Id)));
        var available = Math.Max(0, MainScroll.ActualWidth - 12);
        var fit = ColumnLayoutMath.Columns(available, MinPanelWidth, ColumnGap, Math.Max(1, shownColumns));
        var key = $"{fit}#{string.Join('/', layout.Select(c => string.Join('|', c.Where(slot => _panels.ContainsKey(slot.Id)).Select(slot => slot.Id))))}";
        if (!force && key == _arrangedKey) return;
        _arrangedKey = key;

        var drawn = DashboardLayoutPlanner.Fit(
            layout.Select(c => (IReadOnlyList<DashboardCardSlot>)c.Where(slot => _panels.ContainsKey(slot.Id)).ToList()).ToList(),
            fit, id => _panels.TryGetValue(id, out var panel) ? EstimateHeight(panel.CurrentData) : 0);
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
            : 90 + provider.Windows.Count * 64
              + (provider.AuthRequired ? 90 : string.IsNullOrWhiteSpace(provider.Error) ? 0 : 110)
              + (DashboardFormat.HasIncident(provider) ? 130 : 0)
              + (provider.Credits != null ? 30 : 0)
              + (provider.Cost != null ? 250 : 0)
              + ApiSectionHeight(provider.ApiCredits)
              + GeminiApiSectionHeight(provider.GeminiApi);

    /// <summary>The Claude API credits section: about 150 plus a row per rendered contributor when Ok, a line otherwise, nothing without a key.</summary>
    private static double ApiSectionHeight(ApiCreditsInfo? api) => api == null ? 0
        : api.State == ApiCreditsState.NoKey ? 0
        : api.State != ApiCreditsState.Ok ? 70
        : 150 + 28 * DashboardProviderPanel.ApiUseRowCount(api);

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
        _syncingControls = true;
        try { RangeBar.SelectedItem = item; }
        finally { _syncingControls = false; }
    }

    private void OnRangeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_disposed || _syncingControls) return;
        try
        {
            if (sender.SelectedItem is not { Tag: int days }) return;
            if (_view.CostRangeDays == days) return;
            _view.CostRangeDays = days;
            ViewChanged?.Invoke(this, true);
        }
        catch (Exception ex) { App.LogHandled("Dashboard cost period change failed", ex); }
    }

    // ---- Arranging ----

    private void OnArrangeClicked(object sender, RoutedEventArgs e) => SetArranging(ArrangeToggle.IsChecked == true);

    private void OnArrangeDoneClicked(object sender, RoutedEventArgs e) => SetArranging(false);

    private void SetArranging(bool on)
    {
        if (_disposed) return;
        try
        {
            _arranging = on;
            if (ArrangeToggle.IsChecked != on) ArrangeToggle.IsChecked = on;
            ArrangeBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ArrangeScroll.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ProvidersGrid.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            if (on) BuildArrangeTiles(force: true);
            else ClearArrangeTiles();
        }
        catch (Exception ex) { App.LogHandled("Dashboard arrange toggle failed", ex); }
    }

    private IReadOnlyList<string> CardIds() => _snapshot?.Providers.Select(p => p.Id).ToList() ?? [];

    /// <summary>
    /// The arranging view: every card as a tile in the layout's own columns (not collapsed to the window, so a tile's
    /// place is its saved place), hidden cards dimmed, empty columns still there as drop targets.
    /// </summary>
    private void BuildArrangeTiles(bool force)
    {
        var ids = CardIds();
        var layout = DashboardLayoutPlanner.Columns(_view, ids);
        var names = _snapshot?.Providers.ToDictionary(p => p.Id, p => p, StringComparer.OrdinalIgnoreCase) ?? [];
        var key = string.Join('/', layout.Select(c => string.Join('|', c.Select(slot =>
            $"{slot.Id}{(slot.Hidden ? "-" : "")}{names.GetValueOrDefault(slot.Id)?.DisplayName}"))));
        if (!force && key == _tilesKey) return;
        _tilesKey = key;
        ClearArrangeTiles();

        _syncingControls = true;
        try { ColumnsBox.SelectedIndex = layout.Count - 1; }
        finally { _syncingControls = false; }
        ResetLayoutButton.IsEnabled = !_view.IsDefaultLayout;

        for (var c = 0; c < layout.Count; c++)
        {
            ArrangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 230 });
            var stack = new StackPanel { Spacing = 8, MinHeight = 140, Tag = c, AllowDrop = true, Background = TransparentBrush };
            stack.DragOver += OnColumnDragOver;
            stack.Drop += OnColumnDrop;
            stack.Children.Add(new TextBlock
            {
                Text = layout.Count == 1 ? "COLUMN" : $"COLUMN {c + 1}", Style = (Style)Resources["SectionCaption"], Margin = new Thickness(2, 0, 0, 2)
            });
            for (var i = 0; i < layout[c].Count; i++)
            {
                var slot = layout[c][i];
                stack.Children.Add(BuildTile(slot, names.GetValueOrDefault(slot.Id), c, i, layout.Count, layout[c].Count));
            }
            var zone = new Border
            {
                Child = stack, Padding = new Thickness(10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Background = ThemeBrush("SubtleFillColorSecondaryBrush"), BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush")
            };
            Grid.SetColumn(zone, c);
            ArrangeGrid.Children.Add(zone);
        }
    }

    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);

    private static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];

    private FrameworkElement BuildTile(DashboardCardSlot slot, DashboardProvider? provider, int column, int index, int columns, int count)
    {
        var name = provider?.DisplayName ?? DashboardFormat.ProviderName(slot.Id);
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var gripper = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE76F", FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrush("TextFillColorTertiaryBrush")
        };
        var icon = new Viewbox { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, Child = new PathIcon { Data = DashboardFormat.Icon(slot.Id) } };
        Grid.SetColumn(icon, 1);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = slot.Hidden ? "Hidden" : provider?.Plan is { Length: > 0 } plan ? plan : string.Empty;
        if (detail.Length > 0)
            text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = ThemeBrush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 2);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(TileButton("\uE70E", $"Move {name} up", "up", slot.Id, index > 0));
        actions.Children.Add(TileButton("\uE70D", $"Move {name} down", "down", slot.Id, index < count - 1));
        actions.Children.Add(TileButton("\uE76B", $"Move {name} to the column on the left", "left", slot.Id, column > 0));
        actions.Children.Add(TileButton("\uE76C", $"Move {name} to the column on the right", "right", slot.Id, column < columns - 1));
        actions.Children.Add(TileButton(slot.Hidden ? "\uE7B3" : "\uED1A", slot.Hidden ? $"Show {name}" : $"Hide {name}",
            slot.Hidden ? "show" : "hide", slot.Id, true));
        Grid.SetRow(actions, 1);
        Grid.SetColumnSpan(actions, 3);

        grid.Children.Add(gripper);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(actions);
        var tile = new Border
        {
            Child = grid, Padding = new Thickness(12, 10, 8, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"), BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            Opacity = slot.Hidden ? 0.55 : 1, CanDrag = true, Tag = slot.Id
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, slot.Hidden ? $"{name}, hidden" : name);
        ToolTipService.SetToolTip(tile, $"Drag {name} to another place or column");
        tile.DragStarting += OnTileDragStarting;
        return tile;
    }

    private Button TileButton(string glyph, string label, string action, string id, bool enabled)
    {
        var button = new Button
        {
            Content = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = glyph, FontSize = 12 },
            Padding = new Thickness(8, 5, 8, 5), MinWidth = 0, Background = TransparentBrush, BorderThickness = new Thickness(0),
            Tag = $"{action}|{id}", IsEnabled = enabled
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += OnTileActionClicked;
        return button;
    }

    /// <summary>Detaches every tile and drop-zone handler before the arranging view is rebuilt or left.</summary>
    private void ClearArrangeTiles()
    {
        foreach (var zone in ArrangeGrid.Children.OfType<Border>())
        {
            if (zone.Child is not StackPanel stack) continue;
            stack.DragOver -= OnColumnDragOver;
            stack.Drop -= OnColumnDrop;
            foreach (var tile in stack.Children.OfType<Border>())
            {
                tile.DragStarting -= OnTileDragStarting;
                if (tile.Child is Grid { Children: var parts })
                    foreach (var button in parts.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()))
                        button.Click -= OnTileActionClicked;
            }
            stack.Children.Clear();
        }
        ArrangeGrid.Children.Clear();
        ArrangeGrid.ColumnDefinitions.Clear();
        _tilesKey = string.Empty;
        _dragId = null;
    }

    private void OnTileActionClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: string tag } || tag.Split('|', 2) is not [var action, var id]) return;
            var ids = CardIds();
            var layout = DashboardLayoutPlanner.Columns(_view, ids);
            var (column, index) = Position(layout, id);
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
            if (changed) ApplyLayoutChange();
        }
        catch (Exception ex) { App.LogHandled("Dashboard arrange action failed", ex); }
    }

    private static (int Column, int Index) Position(IReadOnlyList<IReadOnlyList<DashboardCardSlot>> layout, string id)
    {
        for (var c = 0; c < layout.Count; c++)
            for (var i = 0; i < layout[c].Count; i++)
                if (string.Equals(layout[c][i].Id, id, StringComparison.OrdinalIgnoreCase)) return (c, i);
        return (-1, -1);
    }

    private void OnTileDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        try
        {
            if (sender is not FrameworkElement { Tag: string id }) return;
            _dragId = id;
            args.Data.SetText(id);
            args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        }
        catch (Exception ex) { App.LogHandled("Dashboard tile drag failed", ex); }
    }

    private void OnColumnDragOver(object sender, DragEventArgs e)
    {
        if (_dragId == null) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        if (e.DragUIOverride is { } ui)
        {
            ui.Caption = "Move here";
            ui.IsGlyphVisible = false;
        }
    }

    /// <summary>Drops the dragged card into this column, above the first tile whose middle is below the pointer.</summary>
    private void OnColumnDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (_dragId is not { } id || sender is not StackPanel { Tag: int column } stack) return;
            _dragId = null;
            var y = e.GetPosition(stack).Y;
            var index = 0;
            foreach (var tile in stack.Children.OfType<Border>())
            {
                var top = tile.TransformToVisual(stack).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                if (y < top + tile.ActualHeight / 2) break;
                index++;
            }
            if (DashboardLayoutPlanner.Move(_view, CardIds(), id, column, index)) ApplyLayoutChange();
        }
        catch (Exception ex) { App.LogHandled("Dashboard tile drop failed", ex); }
    }

    private void OnColumnsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed || _syncingControls) return;
        try
        {
            var count = ColumnsBox.SelectedIndex + 1;
            if (count >= 1 && DashboardLayoutPlanner.SetColumnCount(_view, CardIds(), count)) ApplyLayoutChange();
        }
        catch (Exception ex) { App.LogHandled("Dashboard column count change failed", ex); }
    }

    private void OnResetLayoutClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DashboardLayoutPlanner.Reset(_view)) ApplyLayoutChange();
        }
        catch (Exception ex) { App.LogHandled("Dashboard layout reset failed", ex); }
    }

    /// <summary>After an arrangement change: tiles, panels (a shown card needs its panel back), columns, summary; then save.</summary>
    private void ApplyLayoutChange()
    {
        if (_arranging) BuildArrangeTiles(force: true);
        if (_snapshot != null)
        {
            UpdateProviders(_snapshot.Providers);
            UpdateSummary(_snapshot);
        }
        Arrange(force: true);
        ViewChanged?.Invoke(this, false);
    }

    /// <summary>One "Room left now" line: icon, name, a bar of what is left and how much, then which window and when.</summary>
    private sealed class HeadroomRow
    {
        public Grid Root { get; } = new() { ColumnSpacing = 10, RowSpacing = 0, Background = TransparentBrush };
        private readonly PathIcon _icon = new();
        private readonly TextBlock _name = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Width = 72, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _left = new() { FontSize = 13, MinWidth = 64, TextAlignment = TextAlignment.Right };
        private readonly TextBlock _detail = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        private string? _id;
        private int _severity = -1;

        public HeadroomRow()
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var iconBox = new Viewbox { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Child = _icon };
            Grid.SetColumn(_name, 1);
            Grid.SetColumn(_bar, 2);
            Grid.SetColumn(_left, 3);
            Grid.SetRow(_detail, 1);
            Grid.SetColumn(_detail, 1);
            Grid.SetColumnSpan(_detail, 3);
            _detail.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
            Root.Children.Add(iconBox);
            Root.Children.Add(_name);
            Root.Children.Add(_bar);
            Root.Children.Add(_left);
            Root.Children.Add(_detail);
        }

        public void Apply(HeadroomEntry entry, DateTime nowUtc)
        {
            if (!string.Equals(_id, entry.ProviderId, StringComparison.Ordinal))
            {
                _id = entry.ProviderId;
                _icon.Data = DashboardFormat.Icon(entry.ProviderId);
            }
            SetText(_name, entry.Name);
            var left = DashboardInsights.HeadroomLeft(entry);
            SetText(_left, left);
            var detail = DashboardInsights.HeadroomDetail(entry, nowUtc);
            SetText(_detail, detail);
            if (Math.Abs(_bar.Value - entry.LeftPercent) >= 0.5) _bar.Value = entry.LeftPercent;
            // Red when almost nothing is left, amber when it is getting low, the accent colour otherwise
            var severity = entry.LeftPercent < 10 ? 2 : entry.LeftPercent < 25 ? 1 : 0;
            if (severity != _severity)
            {
                _severity = severity;
                if (severity == 0) _bar.ClearValue(Control.ForegroundProperty);
                else _bar.Foreground = DashboardFormat.LimitBrush(severity == 2 ? UsageThresholds.Critical : UsageThresholds.Warning);
            }
            var tip = $"{entry.Name}: {left} · {detail}";
            if (!string.Equals(ToolTipService.GetToolTip(Root) as string, tip, StringComparison.Ordinal))
            {
                ToolTipService.SetToolTip(Root, tip);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, tip);
            }
        }
    }

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void OnSettingsClicked(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnTopmostClicked(object sender, RoutedEventArgs e) => TopmostChanged?.Invoke(this, TopmostToggle.IsChecked == true);
    private void OnFullScreenClicked(object sender, RoutedEventArgs e) => FullScreenChanged?.Invoke(this, FullScreenToggle.IsChecked == true);
}
