using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One provider's charts on the dashboard's graphs section: usage history per window, then the daily cost. Binds to a <see cref="DashboardProvider"/>.</summary>
public sealed partial class DashboardGraphCard : UserControl
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data),
        typeof(DashboardProvider), typeof(DashboardGraphCard), new PropertyMetadata(null, OnDataChanged));

    private sealed class WindowChartSlot
    {
        public required StackPanel Root { get; init; }
        public required TextBlock TitleText { get; init; }
        public required BurndownChart Chart { get; init; }
        public required TextBlock MissingText { get; init; }
        /// <summary>Made when the graphs first show days.</summary>
        public DailyPeakChart? Peaks { get; set; }
        public DashboardWindow? LastWindow { get; set; }
    }

    private readonly Dictionary<string, WindowChartSlot> _slots = new(StringComparer.Ordinal);
    private string? _iconProviderId;
    private string _windowsOrder = string.Empty;
    private bool _disposed;

    public DashboardProvider? Data
    {
        get => (DashboardProvider?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public bool HasCostChart => Data?.Cost is { Daily.Count: > 0 };

    /// <summary>True when the provider has neither a window to chart nor daily cost.</summary>
    public bool IsEmpty => Data is { } data && DashboardContent.GraphWindows(data).Count == 0 && !HasCostChart;

    public DashboardGraphCard()
    {
        InitializeComponent();
    }

    /// <summary>Detaches child charts, slots, and property references when removed or closed.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _slots.Values)
        {
            slot.Chart.Cleanup();
            slot.Peaks?.Cleanup();
        }
        _slots.Clear();
        WindowsChartsHost.Children.Clear();
        CostChart.Cleanup();
        HeaderIcon.Data = null;
        _iconProviderId = null;
        _windowsOrder = string.Empty;
        SetValue(DataProperty, null);
        DataContext = null;
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (DashboardGraphCard)d;
        if (card._disposed) return;
        card.Apply(card.Data);
    }

    private void Apply(DashboardProvider? data)
    {
        if (Content is UIElement content)
            content.Visibility = data == null ? Visibility.Collapsed : Visibility.Visible;
        if (data == null) return;
        var windows = DashboardContent.GraphWindows(data);

        if (!string.Equals(_iconProviderId, data.Id, StringComparison.Ordinal))
        {
            _iconProviderId = data.Id;
            HeaderIcon.Data = DashboardFormat.Icon(data.Id);
        }
        if (!string.Equals(HeaderTitle.Text, data.DisplayName, StringComparison.Ordinal))
            HeaderTitle.Text = data.DisplayName;

        var activeKeys = new HashSet<string>(windows.Count, StringComparer.Ordinal);
        foreach (var w in windows) activeKeys.Add(w.Key);

        foreach (var staleKey in _slots.Keys.Where(k => !activeKeys.Contains(k)).ToList())
        {
            if (_slots.Remove(staleKey, out var staleSlot))
            {
                WindowsChartsHost.Children.Remove(staleSlot.Root);
                staleSlot.Chart.Cleanup();
                staleSlot.Peaks?.Cleanup();
            }
        }

        foreach (var window in windows)
        {
            if (!_slots.TryGetValue(window.Key, out var slot))
            {
                slot = CreateSlot();
                _slots[window.Key] = slot;
            }
            if (!DashboardContent.GraphWindowEquals(slot.LastWindow, window))
            {
                slot.LastWindow = window;
                var title = IsExternal(window) ? WindowTitles.InGroup(window.Title) : window.Title;
                if (!string.Equals(slot.TitleText.Text, title, StringComparison.Ordinal))
                    slot.TitleText.Text = title;
                var byDay = window.DailyPeaks.Count > 0;
                if (byDay)
                {
                    if (slot.Peaks == null) slot.Root.Children.Add(slot.Peaks = new DailyPeakChart((Style)Resources["ChartValueStyle"], (Style)Resources["ChartAxisStyle"], (Style)Resources["ChartMissingStyle"]));
                    slot.Peaks.SetPeaks(window.DailyPeaks, window.Accent);
                }
                if (slot.Peaks != null) DashboardFormat.SetVisible(slot.Peaks, byDay);
                slot.Chart.Accent = window.Accent;
                // The hidden chart keeps its last series: it is replaced when it shows again
                if (!byDay) slot.Chart.Series = window.History;
                var readyVis = byDay ? Visibility.Collapsed : DashboardFormat.VisSeriesReady(window.History);
                if (slot.Chart.Visibility != readyVis)
                    slot.Chart.Visibility = readyVis;
                var missingText = DashboardFormat.NoSeriesText(window.History);
                if (ToolTipService.GetToolTip(slot.MissingText) as string != missingText)
                {
                    ToolTipService.SetToolTip(slot.MissingText, missingText);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slot.MissingText, missingText);
                }
                var missingVis = byDay ? Visibility.Collapsed : DashboardFormat.VisSeriesMissing(window.History);
                if (slot.MissingText.Visibility != missingVis)
                    slot.MissingText.Visibility = missingVis;
            }
        }

        var orderKey = string.Join('|', windows.Select(w => $"{w.Key.Length}:{w.Key}"));
        if (!string.Equals(orderKey, _windowsOrder, StringComparison.Ordinal))
        {
            _windowsOrder = orderKey;
            WindowsChartsHost.Children.Clear();
            foreach (var window in windows.Where(w => !IsExternal(w))) WindowsChartsHost.Children.Add(_slots[window.Key].Root);
            var external = windows.Where(IsExternal).ToList();
            if (external.Count > 0) WindowsChartsHost.Children.Add(new TextBlock { Text = WindowTitles.ExternalGroup, Style = (Style)Resources["SubHeading"] });
            foreach (var window in external) WindowsChartsHost.Children.Add(_slots[window.Key].Root);
        }

        // An empty host would still take the card's spacing
        DashboardFormat.SetVisible(WindowsChartsHost, windows.Count > 0);
        var hasCost = HasCostChart;
        var costVis = DashboardFormat.Vis(hasCost);
        if (CostChartSection.Visibility != costVis)
            CostChartSection.Visibility = costVis;
        if (hasCost)
        {
            CostChart.SetSeries(data.Cost!.Daily, data.Cost.Currency);
            // Labelled by the days charted: "Today" charts the last week so it has days to compare with
            var range = $"{data.Cost.Daily.Count} days";
            if (!string.Equals(CostRangeText.Text, range, StringComparison.Ordinal)) CostRangeText.Text = range;
        }
        else
            CostChart.SetSeries([], "USD");

        var emptyVis = DashboardFormat.Vis(IsEmpty);
        if (EmptyMessage.Visibility != emptyVis)
            EmptyMessage.Visibility = emptyVis;
    }

    private static bool IsExternal(DashboardWindow window) => window.Kind == DashboardWindowKind.Extra && WindowTitles.IsExternal(window.Title);

    private WindowChartSlot CreateSlot()
    {
        var root = new StackPanel { Spacing = 4 };
        var titleText = new TextBlock { Style = (Style)Resources["ChartTitleStyle"] };
        var chart = new BurndownChart();
        var missingText = new TextBlock { Text = "No data yet", Style = (Style)Resources["ChartMissingStyle"] };

        root.Children.Add(titleText);
        root.Children.Add(chart);
        root.Children.Add(missingText);

        return new WindowChartSlot
        {
            Root = root,
            TitleText = titleText,
            Chart = chart,
            MissingText = missingText
        };
    }
}
