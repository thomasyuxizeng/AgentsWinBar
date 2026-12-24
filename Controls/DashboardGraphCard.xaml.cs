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
        public required TextBlock UsedText { get; init; }
        /// <summary>"→ 98%": where it is heading at the reset; a chip instead when it runs out first.</summary>
        public required TextBlock HeadingText { get; init; }
        public required StateChip OutChip { get; init; }
        public required StackPanel Numbers { get; init; }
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
    public bool IsEmpty => Data is { Windows.Count: 0 } && !HasCostChart;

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

        if (!string.Equals(_iconProviderId, data.Id, StringComparison.Ordinal))
        {
            _iconProviderId = data.Id;
            HeaderIcon.Data = DashboardFormat.Icon(data.Id);
        }
        if (!string.Equals(HeaderTitle.Text, data.DisplayName, StringComparison.Ordinal))
            HeaderTitle.Text = data.DisplayName;

        var activeKeys = new HashSet<string>(data.Windows.Count, StringComparer.Ordinal);
        foreach (var w in data.Windows) activeKeys.Add(w.Key);

        foreach (var staleKey in _slots.Keys.Where(k => !activeKeys.Contains(k)).ToList())
        {
            if (_slots.Remove(staleKey, out var staleSlot))
            {
                WindowsChartsHost.Children.Remove(staleSlot.Root);
                staleSlot.Chart.Cleanup();
                staleSlot.Peaks?.Cleanup();
            }
        }

        foreach (var window in data.Windows)
        {
            if (!_slots.TryGetValue(window.Key, out var slot))
            {
                slot = CreateSlot();
                _slots[window.Key] = slot;
            }
            if (!DashboardContent.GraphWindowEquals(slot.LastWindow, window))
            {
                slot.LastWindow = window;
                if (!string.Equals(slot.TitleText.Text, window.Title, StringComparison.Ordinal))
                    slot.TitleText.Text = window.Title;
                var used = $"{Math.Max(0, window.UsedPercent):F0}%";
                if (!string.Equals(slot.UsedText.Text, used, StringComparison.Ordinal))
                    slot.UsedText.Text = used;
                var heading = window.History.ProjectedAtReset;
                DashboardFormat.SetText(slot.HeadingText, heading is <= 100 ? $"→ {heading:F0}%" : string.Empty);
                DashboardFormat.SetVisible(slot.HeadingText, heading is <= 100);
                slot.OutChip.Set(heading > 100 ? PaceMark.RunsOut : PaceMark.None, "Out early");
                var numbers = $"{used} used" + (heading is not { } at ? string.Empty
                    : at > 100 ? "\nAt this pace it runs out before the reset" : $"\nAt this pace {at:F0}% at the reset");
                if (ToolTipService.GetToolTip(slot.Numbers) as string != numbers)
                {
                    ToolTipService.SetToolTip(slot.Numbers, numbers);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slot.UsedText, numbers.Replace("\n", ". "));
                }
                if (slot.Chart.Accent != window.Accent)
                    slot.Chart.Accent = window.Accent;
                var byDay = window.DailyPeaks.Count > 0;
                if (byDay)
                {
                    if (slot.Peaks == null) slot.Root.Children.Add(slot.Peaks = new DailyPeakChart((Style)Resources["ChartUsedStyle"]));
                    slot.Peaks.SetPeaks(window.DailyPeaks);
                }
                if (slot.Peaks != null) DashboardFormat.SetVisible(slot.Peaks, byDay);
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

        var orderKey = string.Join('|', data.Windows.Select(w => $"{w.Key.Length}:{w.Key}"));
        if (!string.Equals(orderKey, _windowsOrder, StringComparison.Ordinal))
        {
            _windowsOrder = orderKey;
            WindowsChartsHost.Children.Clear();
            foreach (var window in data.Windows)
                WindowsChartsHost.Children.Add(_slots[window.Key].Root);
        }

        // An empty host would still take the card's spacing
        DashboardFormat.SetVisible(WindowsChartsHost, data.Windows.Count > 0);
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

    private WindowChartSlot CreateSlot()
    {
        var root = new StackPanel { Spacing = 6 };
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock { Style = (Style)Resources["ChartTitleStyle"] };
        var usedText = new TextBlock { Style = (Style)Resources["ChartNowStyle"] };
        var headingText = new TextBlock { Style = (Style)Resources["ChartUsedStyle"] };
        var outChip = new StateChip { Visibility = Visibility.Collapsed };
        var numbers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Background = DashboardFormat.TransparentBrush };
        numbers.Children.Add(headingText);
        numbers.Children.Add(outChip);
        numbers.Children.Add(usedText);
        Grid.SetColumn(numbers, 1);
        header.Children.Add(titleText);
        header.Children.Add(numbers);

        var chart = new BurndownChart { IsCompact = true, PlotHeight = 88 };
        var missingText = new TextBlock { Text = "No data yet", Style = (Style)Resources["ChartMissingStyle"] };

        root.Children.Add(header);
        root.Children.Add(chart);
        root.Children.Add(missingText);

        return new WindowChartSlot
        {
            Root = root,
            TitleText = titleText,
            UsedText = usedText,
            HeadingText = headingText,
            OutChip = outChip,
            Numbers = numbers,
            Chart = chart,
            MissingText = missingText
        };
    }
}
