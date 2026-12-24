using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One line of "Where to work next": an allowance's week as its card shows it, how much is left a day, what would go unused, and the 5-hour window.</summary>
public sealed partial class AllowanceRow : UserControl
{
    private string? _providerId;
    private WindowLine? _line;
    private string? _tip;
    private bool? _compact;

    /// <summary>The row was clicked: the card to scroll to.</summary>
    public event EventHandler<string>? Opened;

    public AllowanceRow() => InitializeComponent();

    public void Cleanup()
    {
        RowButton.Click -= OnClick;
        ToolTipService.SetToolTip(RowButton, null);
        Meter.Cleanup();
        Icon.Data = null;
        Opened = null;
    }

    /// <summary>The same columns for the rows and their captions: icon, name, bar, weekly used, resets in, left per day, unused at reset, 5-hour used.</summary>
    internal static void SetColumns(Grid grid, bool compact)
    {
        grid.ColumnSpacing = compact ? 8 : 12;
        grid.ColumnDefinitions.Clear();
        foreach (var width in compact ? new double[] { 16, 160, 0, 42, 46, 40, 46, 42 } : [16, 210, 0, 66, 54, 66, 84, 66])
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width > 0 ? new GridLength(width) : new GridLength(1, GridUnitType.Star) });
    }

    public void Apply(Allowance allowance, bool useNext, DateTime nowUtc)
    {
        if (!string.Equals(_providerId, allowance.ProviderId, StringComparison.Ordinal))
        {
            _providerId = allowance.ProviderId;
            Icon.Data = DashboardFormat.Icon(allowance.ProviderId);
        }
        DashboardFormat.SetText(NameText, allowance.Name);
        DashboardFormat.SetText(UsedText, allowance.Line.Percent);
        DashboardFormat.SetText(ResetsText, allowance.Line.Reset);
        DashboardFormat.SetText(PerDayText, AllowanceRanking.LeftPerDay(allowance));
        DashboardFormat.SetText(UnusedText, AllowanceRanking.Unused(allowance));
        if (_line != allowance.Line)
        {
            _line = allowance.Line;
            Meter.Show(allowance.Line);
            BarColours.ShowState(UsedText, allowance.Line);
        }
        DashboardFormat.SetText(SessionText, AllowanceRanking.SessionUsed(allowance));
        BarColours.Emphasise(SessionText, allowance.Session?.Mark == PaceMark.Locked ? StateEmphasis.Critical
            : BarColours.Emphasis(UsageThresholds.Level(allowance.Session?.UsedPercent ?? 0)), quiet: true);
        AgeText.Set(allowance.OldReadingUtc is { } read ? new(StateEmphasis.Caution, StaleCaption.Old(read, nowUtc)) : null);
        DashboardFormat.SetVisible(NextPill, useNext);
        var opacity = allowance.OldReadingUtc != null ? DashboardFormat.OldNumbersOpacity : 1;
        foreach (var number in new UIElement[] { Meter, UsedText, ResetsText, PerDayText, UnusedText, SessionText })
            if (number.Opacity != opacity) number.Opacity = opacity;

        var tip = AllowanceRanking.Tip(allowance);
        if (string.Equals(_tip, tip, StringComparison.Ordinal)) return;
        _tip = tip;
        ToolTipService.SetToolTip(RowButton, tip);
        AutomationProperties.SetName(RowButton, (useNext ? "Use next: " : string.Empty) + tip.Replace("\n", ". "));
    }

    public void SetCompact(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        SetColumns(Root, compact);
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        try { if (_providerId != null) Opened?.Invoke(this, _providerId); }
        catch (Exception ex) { App.LogHandled("Dashboard allowance click failed", ex); }
    }
}
