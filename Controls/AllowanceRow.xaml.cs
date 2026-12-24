using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One line of "Where to work next": an allowance, what is left of it, when it resets, and what to know before picking it.</summary>
public sealed partial class AllowanceRow : UserControl
{
    private string? _providerId;
    private double _fill = -1;
    private double _time = -2;
    private string? _tip;
    private bool? _compact;

    /// <summary>The row was clicked: the card to scroll to.</summary>
    public event EventHandler<string>? Opened;

    public AllowanceRow() => InitializeComponent();

    public void Cleanup()
    {
        RowButton.Click -= OnClick;
        ToolTipService.SetToolTip(RowButton, null);
        Icon.Data = null;
        Opened = null;
    }

    public void Apply(Allowance allowance, bool useNext, DateTime nowUtc)
    {
        if (!string.Equals(_providerId, allowance.ProviderId, StringComparison.Ordinal))
        {
            _providerId = allowance.ProviderId;
            Icon.Data = DashboardFormat.Icon(allowance.ProviderId);
        }
        var left = AllowanceRanking.LeftText(allowance);
        var resets = AllowanceRanking.ResetsText(allowance, nowUtc);
        var budget = AllowanceRanking.BudgetText(allowance);
        var note = AllowanceRanking.NoteText(allowance, nowUtc);
        DashboardFormat.SetText(NameText, allowance.Name);
        DashboardFormat.SetText(LeftText, left);
        DashboardFormat.SetText(ResetsText, resets);
        DashboardFormat.SetText(BudgetText, budget);
        var (mark, state, quiet) = AllowanceRanking.Mark(allowance, nowUtc);
        Chip.Set(mark, state);
        DashboardFormat.SetText(NoteText, quiet);
        DashboardFormat.SetVisible(NoteText, quiet.Length > 0);
        DashboardFormat.SetVisible(StaleIcon, allowance.IsStale);
        DashboardFormat.SetVisible(NextPill, useNext);

        // Half a point is under a pixel here: smaller changes are not worth a layout pass. What reads "0%" draws nothing
        var fill = allowance.LeftPercent < 1 ? 0 : allowance.LeftPercent;
        if (Math.Abs(_fill - fill) >= 0.5 || fill == 0 && _fill != 0)
        {
            _fill = fill;
            FillOn.Width = new GridLength(_fill, GridUnitType.Star);
            FillOff.Width = new GridLength(100 - _fill, GridUnitType.Star);
        }
        var time = allowance.TimeLeftPercent ?? -1;
        DashboardFormat.SetVisible(TimeGrid, time >= 0);
        if (time >= 0 && Math.Abs(_time - time) >= 0.5)
        {
            _time = time;
            TimeOn.Width = new GridLength(time, GridUnitType.Star);
            TimeOff.Width = new GridLength(100 - time, GridUnitType.Star);
        }
        // The bar is about the budget alone: with the session full but half the week left it stays calm, and the chip says to wait
        var held = allowance.State != AllowanceState.Open;
        var brush = held && allowance.HoldingIsBudget ? DashboardFormat.CriticalBrush
            : allowance.Pace == AllowancePace.Fast ? DashboardFormat.WarningBrush : DashboardFormat.NormalBrush;
        if (!ReferenceEquals(Fill.Background, brush)) Fill.Background = brush;

        var tip = string.Join("\n", new[]
        {
            $"{allowance.Name}: {left} left",
            resets.Length > 1 ? $"Resets: in {resets}" : string.Empty,
            budget.Length > 0 ? $"Budget: {(budget == AllowanceRanking.AllOfIt ? "all of it" : budget)} to finish it by the reset" : string.Empty,
            note
        }.Where(t => t.Length > 0));
        if (string.Equals(_tip, tip, StringComparison.Ordinal)) return;
        _tip = tip;
        ToolTipService.SetToolTip(RowButton, tip);
        AutomationProperties.SetName(RowButton, (useNext ? "Use next: " : string.Empty) + tip.Replace("\n", ". "));
    }

    /// <summary>Without room for every column the note goes under the name.</summary>
    public void SetCompact(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        NoteColumn.Width = new GridLength(compact ? 0 : 156);
        NameColumn.Width = new GridLength(compact ? 156 : 148);
        Grid.SetRow(NoteHost, compact ? 1 : 0);
        Grid.SetColumn(NoteHost, compact ? 1 : 6);
        Grid.SetColumnSpan(NoteHost, compact ? 5 : 1);
        NoteHost.Margin = new Thickness(compact ? 0 : 4, 0, 0, 0);
        // The empty last column still takes its gap; give the space back
        Root.Margin = new Thickness(0, 0, compact ? -12 : 0, 0);
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        try { if (_providerId != null) Opened?.Invoke(this, _providerId); }
        catch (Exception ex) { App.LogHandled("Dashboard allowance click failed", ex); }
    }
}
