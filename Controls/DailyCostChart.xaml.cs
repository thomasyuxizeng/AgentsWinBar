using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace AgentsWinBar.Controls;

public sealed partial class DailyCostChart : UserControl
{
    private IReadOnlyList<DailyCost> _series = [];
    private string _currency = "USD";
    private bool _disposed;
    private SolidColorBrush? _baselineBrush;
    private SolidColorBrush? _barBrush;

    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series),
        typeof(IReadOnlyList<DailyCost>), typeof(DailyCostChart), new PropertyMetadata(null, OnSeriesChanged));
    public static readonly DependencyProperty CurrencyProperty = DependencyProperty.Register(nameof(Currency),
        typeof(string), typeof(DailyCostChart), new PropertyMetadata("USD", OnSeriesChanged));

    /// <summary>Bindable alternative to <see cref="SetSeries"/> (used by the dashboard).</summary>
    public IReadOnlyList<DailyCost>? Series { get => (IReadOnlyList<DailyCost>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string Currency { get => (string)GetValue(CurrencyProperty); set => SetValue(CurrencyProperty, value); }

    /// <summary>Height of the bar area in DIPs (default 90).</summary>
    public double PlotHeight { get => Plot.Height; set { Plot.Height = value; Draw(); } }

    public DailyCostChart() => InitializeComponent();

    /// <summary>Detaches handlers, clears plotted bars and tooltips, and releases series references on close.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        Plot.SizeChanged -= OnPlotSizeChanged;
        ClearBars();
        _baselineBrush = null;
        _barBrush = null;
        _series = [];
        _drawnSeries = null;
        _drawnCurrency = null;
        SetValue(SeriesProperty, null);
        DataContext = null;
    }

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (DailyCostChart)d;
        if (chart._disposed) return;
        chart.SetSeries(chart.Series ?? [], chart.Currency);
    }

    public void SetSeries(IReadOnlyList<DailyCost> series, string currency)
    {
        if (_disposed) return;
        _series = series;
        _currency = currency;
        Draw();
    }

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try { Draw(); }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<DailyCostChart>>().LogError(ex, "Daily cost chart size update failed"); }
    }

    private IReadOnlyList<DailyCost>? _drawnSeries;
    private string? _drawnCurrency;
    private double _drawnWidth = -1;
    private double _drawnHeight = -1;
    private Rectangle? _baseline;
    private readonly List<(Rectangle Bar, string Tip)> _bars = [];   // oldest day first

    private void ClearBars()
    {
        foreach (var (bar, _) in _bars) ToolTipService.SetToolTip(bar, null);
        _bars.Clear();
        _baseline = null;
        Plot.Children.Clear();
    }

    private void Draw()
    {
        if (_disposed) return;
        if (_drawnSeries != null && _drawnCurrency == _currency && _drawnWidth == Plot.ActualWidth &&
            _drawnHeight == Plot.Height && DashboardContent.SequenceEquals(_drawnSeries, _series, DashboardContent.DailyEquals)) return;
        _drawnSeries = _series;
        _drawnCurrency = _currency;
        _drawnWidth = Plot.ActualWidth;
        _drawnHeight = Plot.Height;
        if (_series.Count == 0)
        {
            ClearBars();
            StartLabel.Text = EndLabel.Text = string.Empty;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, string.Empty);
            return;
        }
        if (Plot.ActualWidth <= 0)
        {
            ClearBars();
            return;
        }
        var max = Math.Max(0.01m, _series.Max(d => d.TotalCost));
        var slot = Plot.ActualWidth / _series.Count;
        _baselineBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(90, 128, 128, 128));
        _barBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212));
        if (_baseline == null)
        {
            _baseline = new Rectangle { Height = 1, Fill = _baselineBrush };
            Plot.Children.Add(_baseline);
        }
        _baseline.Width = Plot.ActualWidth;
        Canvas.SetTop(_baseline, Plot.Height - 1);

        // The bars already shown stay, counted from the newest day: a new figure for today or another period changes few
        // tooltips, which are the expensive part of a bar
        var kept = Math.Min(_bars.Count, _series.Count);
        for (var extra = _bars.Count - kept; extra > 0; extra--)
        {
            ToolTipService.SetToolTip(_bars[extra - 1].Bar, null);
            Plot.Children.Remove(_bars[extra - 1].Bar);
        }
        _bars.RemoveRange(0, _bars.Count - kept);
        var added = new List<(Rectangle Bar, string Tip)>(_series.Count - kept);
        for (var i = kept; i < _series.Count; i++)
        {
            var bar = new Rectangle { Fill = _barBrush };
            Plot.Children.Add(bar);
            added.Add((bar, string.Empty));
        }
        _bars.InsertRange(0, added);

        for (var i = 0; i < _series.Count; i++)
        {
            var day = _series[i];
            var (bar, shownTip) = _bars[i];
            var height = Math.Max(2, (double)(day.TotalCost / max) * (Plot.Height - 8));
            // 90 bars in a narrow card leave no room for a 3 DIP gap; keep about a quarter of the slot as the gap there
            var gap = Math.Min(3, slot / 4);
            bar.Width = Math.Max(1, slot - gap);
            bar.Height = height;
            bar.RadiusX = bar.RadiusY = Math.Min(2, slot / 4);
            Canvas.SetLeft(bar, i * slot + gap / 2);
            Canvas.SetTop(bar, Plot.Height - height);
            var tip = $"{day.Date:d MMM}: {CostFormatter.Money(day.TotalCost, _currency)} estimated · {CostFormatter.Tokens(day.TotalTokens)} tokens";
            if (tip == shownTip) continue;
            ToolTipService.SetToolTip(bar, tip);
            _bars[i] = (bar, tip);
        }
        StartLabel.Text = _series[0].Date.ToString("d MMM");
        EndLabel.Text = _series[^1].Date.ToString("d MMM");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this,
            $"Daily estimated cost, {_series[0].Date:d MMM} to {_series[^1].Date:d MMM}. Hover bars for cost and tokens.");
    }
}
