using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace AgentsWinBar.Controls;

/// <summary>One bar a day: how much of a window was used at its highest. The scale is always 0 to 100%, with a line at the limit.</summary>
public sealed partial class DailyPeakChart : Grid
{
    private const double PlotHeight = 72;
    private static readonly SolidColorBrush LimitLine = new(Color.FromArgb(90, 128, 128, 128));
    private readonly Canvas _plot = new() { Height = PlotHeight };
    private readonly TextBlock _from;
    private readonly TextBlock _to;
    private readonly TextBlock _summary;
    private IReadOnlyList<DailyPeak> _peaks = [];
    private double _drawnWidth = -1;
    private bool _disposed;

    public DailyPeakChart(Style caption)
    {
        RowSpacing = 4;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _from = new TextBlock { Style = caption, FontSize = 10 };
        _to = new TextBlock { Style = caption, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right };
        _summary = new TextBlock { Style = caption, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
        SetRow(_from, 1);
        SetRow(_to, 1);
        SetRow(_summary, 1);
        Children.Add(_plot);
        Children.Add(_from);
        Children.Add(_to);
        Children.Add(_summary);
        _plot.SizeChanged += OnPlotSizeChanged;
    }

    public void SetPeaks(IReadOnlyList<DailyPeak> peaks)
    {
        if (_disposed || _peaks.SequenceEqual(peaks)) return;
        _peaks = peaks;
        _drawnWidth = -1;
        // Without readings the summary says so by itself
        var any = peaks.Any(p => p.Percent != null);
        DashboardFormat.SetVisible(_plot, any);
        DashboardFormat.SetVisible(_from, any);
        DashboardFormat.SetVisible(_to, any);
        var full = DailyPeakBuilder.Summary(peaks);
        DashboardFormat.SetText(_summary, DailyPeakBuilder.Short(peaks));
        ToolTipService.SetToolTip(_summary, full);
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
        foreach (var y in new[] { 0, PlotHeight - 1 })
        {
            var line = new Rectangle { Width = _plot.ActualWidth, Height = 1, Fill = LimitLine };
            Canvas.SetTop(line, y);
            _plot.Children.Add(line);
        }
        for (var i = 0; i < _peaks.Count; i++)
        {
            var peak = _peaks[i];
            if (peak.Percent is { } percent)
            {
                var height = Math.Max(2, Math.Min(100, percent) / 100 * PlotHeight);
                var bar = new Rectangle { Width = width, Height = height, RadiusX = 2, RadiusY = 2, Fill = DashboardFormat.LevelBrush(percent) };
                Canvas.SetLeft(bar, i * slot + (slot - width) / 2);
                Canvas.SetTop(bar, PlotHeight - height);
                _plot.Children.Add(bar);
            }
            var hit = new Rectangle { Width = slot, Height = PlotHeight, Fill = DashboardFormat.TransparentBrush };
            Canvas.SetLeft(hit, i * slot);
            ToolTipService.SetToolTip(hit, peak.Percent is { } p ? $"{peak.Date:ddd d MMM}: up to {Math.Floor(p):0}% used" : $"{peak.Date:ddd d MMM}: no reading");
            _plot.Children.Add(hit);
        }
        DashboardFormat.SetText(_from, $"{_peaks[0].Date:d MMM}");
        DashboardFormat.SetText(_to, $"{_peaks[^1].Date:d MMM}");
    }
}
