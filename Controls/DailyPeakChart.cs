using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace AgentsWinBar.Controls;

/// <summary>One bar a day: how much of a window was used at its highest. The scale is always 0 to 100%, with a line at the limit, and the highest day has its value on it.</summary>
public sealed partial class DailyPeakChart : Grid
{
    private const double PlotHeight = 104;
    private const double BarsHeight = PlotHeight - ChartLabels.StripHeight;
    private readonly Canvas _plot = new() { Height = PlotHeight };
    private readonly TextBlock _from;
    private readonly TextBlock _to;
    private readonly TextBlock _none;
    private readonly Style _value;
    private readonly Style _axis;
    private IReadOnlyList<DailyPeak> _peaks = [];
    private WindowAccent _accent;
    private double _drawnWidth = -1;
    private bool _disposed;

    public DailyPeakChart(Style value, Style axis, Style none)
    {
        _value = value;
        _axis = axis;
        RowSpacing = 2;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _from = new TextBlock { Style = axis };
        _to = new TextBlock { Style = axis, HorizontalAlignment = HorizontalAlignment.Right };
        _none = new TextBlock { Text = "No readings", Style = none, Visibility = Visibility.Collapsed };
        SetRow(_from, 1);
        SetRow(_to, 1);
        SetRow(_none, 1);
        Children.Add(_plot);
        Children.Add(_from);
        Children.Add(_to);
        Children.Add(_none);
        _plot.SizeChanged += OnPlotSizeChanged;
    }

    public void SetPeaks(IReadOnlyList<DailyPeak> peaks, WindowAccent accent)
    {
        if (_disposed || _accent == accent && _peaks.SequenceEqual(peaks)) return;
        _accent = accent;
        _peaks = peaks;
        _drawnWidth = -1;
        var any = peaks.Any(p => p.Percent != null);
        DashboardFormat.SetVisible(_plot, any);
        DashboardFormat.SetVisible(_from, any);
        DashboardFormat.SetVisible(_to, any);
        DashboardFormat.SetVisible(_none, !any);
        var full = DailyPeakBuilder.Summary(peaks);
        if (peaks.Count > 0) AutomationProperties.SetName(this, $"Highest use each day, {peaks[0].Date:d MMM} to {peaks[^1].Date:d MMM}. {full}");
        Draw();
    }

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        _plot.SizeChanged -= OnPlotSizeChanged;
        Clear();
        _peaks = [];
    }

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e)
    {
        try { Draw(); }
        catch (Exception ex) { App.LogHandled("Daily peak chart failed", ex); }
    }

    private void Clear()
    {
        foreach (var child in _plot.Children) ToolTipService.SetToolTip(child, null);
        _plot.Children.Clear();
    }

    private void Draw()
    {
        if (_disposed || _peaks.Count == 0 || _plot.ActualWidth <= 0 || Math.Abs(_drawnWidth - _plot.ActualWidth) < 0.5) return;
        _drawnWidth = _plot.ActualWidth;
        Clear();
        var slot = _plot.ActualWidth / _peaks.Count;
        var width = Math.Max(2, slot - Math.Min(4, slot / 4));
        foreach (var y in new[] { ChartLabels.StripHeight, PlotHeight - 1 })
        {
            var line = new Rectangle { Width = _plot.ActualWidth, Height = 1, Fill = BurndownChart.EdgeLine };
            Canvas.SetTop(line, y);
            _plot.Children.Add(line);
        }
        for (var i = 0; i < _peaks.Count; i++)
        {
            var peak = _peaks[i];
            if (peak.Percent is { } percent)
            {
                var height = Math.Max(2, Math.Min(100, percent) / 100 * BarsHeight);
                var bar = new Rectangle { Width = width, Height = height, RadiusX = 2, RadiusY = 2, Fill = BarColours.Used(_accent, UsageThresholds.Level(percent)) };
                Canvas.SetLeft(bar, i * slot + (slot - width) / 2);
                Canvas.SetTop(bar, PlotHeight - height);
                _plot.Children.Add(bar);
            }
            var hit = new Rectangle { Width = slot, Height = PlotHeight, Fill = DashboardFormat.TransparentBrush };
            Canvas.SetLeft(hit, i * slot);
            ToolTipService.SetToolTip(hit, peak.Percent is { } p ? $"{peak.Date:ddd d MMM}: up to {Math.Floor(p):0}% used" : $"{peak.Date:ddd d MMM}: no reading");
            _plot.Children.Add(hit);
        }
        // The last of equally high days: the one nearest to now
        var top = -1;
        for (var i = 0; i < _peaks.Count; i++) if (_peaks[i].Percent is { } p && (top < 0 || p >= _peaks[top].Percent)) top = i;
        if (top >= 0)
        {
            var percent = _peaks[top].Percent!.Value;
            var label = ChartLabels.Add(_plot, _value, $"{Math.Floor(percent):0}%", (top + 0.5) * slot, PlotHeight - Math.Min(100, percent) / 100 * BarsHeight - 1, _plot.ActualWidth);
            ChartLabels.AddLimit(_plot, _axis, label);
        }
        DashboardFormat.SetText(_from, $"{_peaks[0].Date:d MMM}");
        DashboardFormat.SetText(_to, $"{_peaks[^1].Date:d MMM}");
    }
}
