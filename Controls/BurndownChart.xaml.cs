using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace AgentsWinBar.Controls;

/// <summary>A window's use since its last reset, up to the limit's own line, and where it is heading.</summary>
public sealed partial class BurndownChart : UserControl
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series),
        typeof(BurndownSeries), typeof(BurndownChart), new PropertyMetadata(null, OnDataChanged));
    public BurndownSeries? Series { get => (BurndownSeries?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }

    /// <summary>The window's own colour, as on its bar.</summary>
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent),
        typeof(WindowAccent), typeof(BurndownChart), new PropertyMetadata(WindowAccent.None, OnDataChanged));
    public WindowAccent Accent { get => (WindowAccent)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>Room at the right for the value at the end of the dashed line ("100%").</summary>
    private const double Gutter = 34;
    /// <summary>Kept free under 0%, so a line there (2 DIP thick) is drawn whole.</summary>
    private const double FootInset = 2;
    private const double DotSize = 7;
    private const double ProjectionOpacity = 0.75;
    internal static readonly SolidColorBrush EdgeLine = new(Color.FromArgb(90, 128, 128, 128));

    private bool _disposed;
    private bool _drawQueued;
    private BurndownSeries? _drawnSeries;
    private double _drawnWidth = -1;
    private WindowAccent _drawnAccent;

    public BurndownChart()
    {
        InitializeComponent();
        ResetLabel.Margin = new Thickness(0, 0, Gutter, 0);
    }

    /// <summary>Detaches event handlers, clears plotted shapes, and releases series references on window close.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        Plot.SizeChanged -= OnPlotSizeChanged;
        Plot.Children.Clear();
        _drawnSeries = null;
        SetValue(SeriesProperty, null);
        DataContext = null;
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((BurndownChart)d).RequestDraw();

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e) => RequestDraw();

    private void RequestDraw()
    {
        if (_disposed || _drawQueued) return;
        _drawQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _drawQueued = false;
            if (_disposed) return;
            try { Draw(); }
            catch (Exception ex) { App.LogHandled("Usage history draw failed", ex); }
        });
    }

    private void Draw()
    {
        var width = Plot.ActualWidth;
        if (Math.Abs(_drawnWidth - width) < 0.5 && _drawnAccent == Accent && DashboardContent.SeriesEquals(_drawnSeries, Series)) return;
        _drawnWidth = width;
        _drawnAccent = Accent;
        _drawnSeries = Series;
        Plot.Children.Clear();
        var series = Series ?? new BurndownSeries();
        DashboardFormat.SetVisible(Plot, series.IsReady);
        DashboardFormat.SetVisible(AxisLabels, series.IsReady);
        DashboardFormat.SetVisible(Placeholder, !series.IsReady);
        var tip = Describe(series);
        ToolTipService.SetToolTip(Root, tip);
        AutomationProperties.SetName(this, $"Usage since the last reset. {tip.Replace("\n", ". ")}");
        if (width <= Gutter || !series.IsReady) return;

        var right = width - Gutter;
        var used = series.Usage[^1].UsedPercent;
        var level = UsageThresholds.Level(used, series.RunsOut);
        var brush = BarColours.End(Accent, level);
        foreach (var y in new[] { ChartLabels.StripHeight, Plot.Height - 1 })
        {
            var edge = new Rectangle { Width = right, Height = 1, Fill = EdgeLine };
            Canvas.SetTop(edge, y);
            Plot.Children.Add(edge);
        }
        AddLine(series.Usage, BarColours.Used(Accent, level), right, dashed: false);
        AddLine(series.Projection, brush, right, dashed: true);

        var now = ToPlot(series.Usage[^1], right);
        AddDot(now, brush);
        var usedLabel = ChartLabels.Add(Plot, TextStyle("ValueStyle"), $"{Math.Max(0, used):F0}%", now.X - 8, now.Y - 4, right);
        var outLabel = default(Rect);
        if (series.Projection.Count > 1)
        {
            var end = ToPlot(series.Projection[^1], right);
            if (series.RunsOut)
            {
                AddDot(end, brush);
                outLabel = ChartLabels.Add(Plot, TextStyle("ForecastStyle"), series.Forecast, end.X, ChartLabels.StripHeight - 3, width, usedLabel);
            }
            else ChartLabels.AddBeside(Plot, TextStyle("ForecastStyle"), series.Forecast, right + 5, end.Y, Plot.Height);
        }
        ChartLabels.AddLimit(Plot, TextStyle("AxisStyle"), outLabel.Width > 0 ? [usedLabel, outLabel] : [usedLabel]);
    }

    private Style TextStyle(string key) => (Style)Resources[key];

    /// <summary>The chart in words: what is used, where it is heading and how it was read.</summary>
    private static string Describe(BurndownSeries series)
    {
        var samples = DashboardFormat.Plural(series.SampleCount, "sample");
        return string.Join('\n', new[]
        {
            series.IsReady ? $"Used: {Math.Max(0, series.Usage[^1].UsedPercent):F0}%" : series.Message,
            series.Forecast.Length == 0 ? null : series.RunsOut ? $"At this pace: {char.ToLowerInvariant(series.Forecast[0])}{series.Forecast[1..]}" : $"At this pace: {series.Forecast} at the reset",
            series.CapturedAt is { } at ? $"Read: {samples}, last {DashboardFormat.Local(at)}" : "No samples since the last reset yet"
        }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>100% is the top line, under the strip for the values.</summary>
    private Point ToPlot(BurndownPoint point, double right) => new(Math.Clamp(point.ElapsedFraction, 0, 1) * right,
        ChartLabels.StripHeight + BurndownGeometry.Y(point.UsedPercent, Plot.Height - ChartLabels.StripHeight - FootInset, 0));

    private void AddLine(IReadOnlyList<BurndownPoint> points, Brush brush, double right, bool dashed)
    {
        if (points.Count < 2) return;
        var line = new Polyline { Stroke = brush, StrokeThickness = dashed ? 1.5 : 2, StrokeLineJoin = PenLineJoin.Round };
        foreach (var point in points) line.Points.Add(ToPlot(point, right));
        if (dashed)
        {
            line.StrokeDashArray = new DoubleCollection { 3, 3 };
            line.Opacity = ProjectionOpacity;
        }
        Plot.Children.Add(line);
    }

    private void AddDot(Point at, Brush brush)
    {
        var dot = new Ellipse { Width = DotSize, Height = DotSize, Fill = brush };
        Canvas.SetLeft(dot, at.X - DotSize / 2);
        Canvas.SetTop(dot, at.Y - DotSize / 2);
        Plot.Children.Add(dot);
    }
}
