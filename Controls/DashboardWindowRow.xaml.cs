using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One usage window on a dashboard provider panel. Binds to a <see cref="DashboardWindow"/>.</summary>
public sealed partial class DashboardWindowRow : UserControl
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data),
        typeof(DashboardWindow), typeof(DashboardWindowRow), new PropertyMetadata(null, OnDataChanged));

    public DashboardWindow? Data
    {
        get => (DashboardWindow?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>Forwarded to the inner <see cref="UsageMeter"/>, which plays the reset animation.</summary>
    public static readonly DependencyProperty ResetDetectedAtUtcProperty = DependencyProperty.Register(nameof(ResetDetectedAtUtc),
        typeof(DateTime?), typeof(DashboardWindowRow), new PropertyMetadata(null, OnResetDetectedAtUtcChanged));

    public DateTime? ResetDetectedAtUtc
    {
        get => (DateTime?)GetValue(ResetDetectedAtUtcProperty);
        set => SetValue(ResetDetectedAtUtcProperty, value);
    }

    public static readonly DependencyProperty ResetFromPercentProperty = DependencyProperty.Register(nameof(ResetFromPercent),
        typeof(double?), typeof(DashboardWindowRow), new PropertyMetadata(null, OnResetFromPercentChanged));

    public double? ResetFromPercent
    {
        get => (double?)GetValue(ResetFromPercentProperty);
        set => SetValue(ResetFromPercentProperty, value);
    }

    private bool _disposed;
    private bool _suppressFullRefresh;
    private DashboardWindow? _currentData;

    public DashboardWindow? CurrentData => _currentData ?? Data;

    private static void OnResetFromPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (DashboardWindowRow)d;
        if (!row._disposed) row.Meter.ResetFromPercent = (double?)e.NewValue;
    }

    private static void OnResetDetectedAtUtcChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (DashboardWindowRow)d;
        if (!row._disposed) row.Meter.ResetDetectedAtUtc = (DateTime?)e.NewValue;
    }

    public DashboardWindowRow()
    {
        InitializeComponent();
    }

    /// <summary>Stops child meter listeners/animations and detaches compiled bindings when the row is discarded or closed.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        Meter.Cleanup();
        Header.Line = null;
        _currentData = null;
        Bindings?.StopTracking();
        SetValue(DataProperty, null);
        DataContext = null;
    }

    /// <summary>The window's length, elapsed time and last change (the panel's "Show details").</summary>
    public bool ShowDetails { get; private set; }

    /// <summary>Sets the details state, redrawing once when it changed.</summary>
    public void SetDetails(bool showDetails)
    {
        if (_disposed || ShowDetails == showDetails) return;
        ShowDetails = showDetails;
        if (_currentData != null && !ReferenceEquals(_currentData, Data))
        {
            _suppressFullRefresh = true;
            try
            {
                Data = _currentData;
            }
            finally
            {
                _suppressFullRefresh = false;
            }
        }
        Bindings.Update();
    }

    /// <summary>How much of the window before this one was used (a dot on the bar); null when that is unknown.</summary>
    public void SetPrevious(double? usedPercent)
    {
        var value = usedPercent ?? -1;
        if (!_disposed && !Meter.PreviousPercent.Equals(value)) Meter.PreviousPercent = value;
    }

    public void ApplyClockTick(DashboardWindow updated)
    {
        if (_disposed) return;
        _currentData = updated;
        RefreshTimesCore(updated);
    }

    public void RefreshTimes()
    {
        if (_disposed || CurrentData is not { } data) return;
        RefreshTimesCore(data);
    }

    private void RefreshTimesCore(DashboardWindow data)
    {
        var time = DashboardFormat.Time(data.ElapsedPercent);
        if (!Meter.TimePercent.Equals(time)) Meter.TimePercent = time;
        ShowLine(data);
        if (ShowDetails) DashboardFormat.SetText(WindowDetailText, DashboardFormat.WindowDetail(data));
    }

    private void ShowLine(DashboardWindow? data)
    {
        var line = data == null ? WindowLine.Empty : WindowLine.For(data, DateTime.UtcNow);
        if (line == Header.Line) return;
        Header.Line = line;
        Meter.Tip = line.Tip;
        // Half a point is about a pixel on the widest bar
        if (Math.Abs(Meter.HeadingPercent - line.HeadingPercent) >= 0.5) Meter.HeadingPercent = line.HeadingPercent;
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (DashboardWindowRow)d;
        if (control._disposed || control._suppressFullRefresh) return;
        control._currentData = control.Data;
        if (control.Content is UIElement content) content.Visibility = control.Data == null ? Visibility.Collapsed : Visibility.Visible;
        control.ShowLine(control.Data);
        control.Bindings.Update();
    }
}
