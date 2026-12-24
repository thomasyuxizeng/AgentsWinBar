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

    private DateTime? _oldReadingUtc;
    private bool _inGroup;

    /// <summary>Adds the Elapsed column (the panel's "Show details").</summary>
    public void SetDetails(bool showDetails)
    {
        if (!_disposed) Header.ShowDetails = showDetails;
    }

    /// <summary>When an old reading was made (null: fresh), and whether the row stands under its group's own heading.</summary>
    public void SetContext(DateTime? oldReadingUtc, bool inGroup)
    {
        if (_disposed || _oldReadingUtc == oldReadingUtc && _inGroup == inGroup) return;
        _oldReadingUtc = oldReadingUtc;
        _inGroup = inGroup;
        ShowLine(CurrentData);
    }

    public void ApplyClockTick(DashboardWindow updated)
    {
        if (_disposed) return;
        _currentData = updated;
        ShowLine(updated);
    }

    public void RefreshTimes()
    {
        if (!_disposed && CurrentData is { } data) ShowLine(data);
    }

    private void ShowLine(DashboardWindow? data)
    {
        var line = data == null ? WindowLine.Empty : WindowLine.For(data, DateTime.UtcNow, _oldReadingUtc);
        if (_inGroup) line = line with { Title = WindowTitles.InGroup(line.Title) };
        if (line == Header.Line) return;
        Header.Line = line;
        Meter.Show(line);
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (DashboardWindowRow)d;
        if (control._disposed) return;
        control._currentData = control.Data;
        if (control.Content is UIElement content) content.Visibility = control.Data == null ? Visibility.Collapsed : Visibility.Visible;
        control.ShowLine(control.Data);
        control.Bindings.Update();
    }
}
