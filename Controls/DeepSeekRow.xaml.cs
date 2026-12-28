using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One line of the DeepSeek card: a route's use in one of its windows (<see cref="DeepSeekLine"/>).</summary>
public sealed partial class DeepSeekRow : UserControl
{
    private DeepSeekLine? _line;
    private DeepSeekColumns? _columns;

    public DeepSeekRow() => InitializeComponent();

    public void Cleanup()
    {
        ToolTipService.SetToolTip(Root, null);
        Meter.Cleanup();
    }

    internal void SetColumns(DeepSeekColumns columns)
    {
        if (_columns == columns) return;
        _columns = columns;
        DeepSeekCard.SetColumns(Root, columns, NameText, WindowText, Meter, UsedText, AllowanceText, RequestsText, TokensText, ResetText, BlockedText);
        ShowMeter();
    }

    public void Apply(DeepSeekLine line)
    {
        // The dashboard's clock sends a line every tick; most say the same as before
        if (_line == line) return;
        _line = line;
        DashboardFormat.SetText(NameRun, line.IsFirst ? line.Name : string.Empty);
        DashboardFormat.SetText(PlanRun, line.IsFirst ? "  " + line.Plan : string.Empty);
        DashboardFormat.SetText(WindowText, line.Window);
        Meter.Percent = Math.Max(0, line.UsedPercent);
        Meter.TimePercent = line.TimePercent;
        ShowMeter();
        DashboardFormat.SetText(UsedText, line.Used);
        BarColours.Emphasise(UsedText, line is { IsBlocked: true, UsedPercent: 100 } ? StateEmphasis.Critical : StateEmphasis.Plain,
            quiet: line.Used == WindowLine.NoValue);
        DashboardFormat.SetText(AllowanceText, line.Allowance);
        DashboardFormat.SetText(RequestsText, line.Requests);
        DashboardFormat.SetText(TokensText, line.Tokens);
        DashboardFormat.SetText(ResetText, line.Reset);
        DashboardFormat.SetText(BlockedText, line.BlockedUntil);
        BarColours.Emphasise(BlockedText, line.IsBlocked ? StateEmphasis.Critical : StateEmphasis.Plain, quiet: true);
        ToolTipService.SetToolTip(Root, line.Tip);
        AutomationProperties.SetName(this, line.Tip.Replace("\n", ". "));
    }

    /// <summary>A bar only where the allowance is known, and where the card has room for one.</summary>
    private void ShowMeter() => DashboardFormat.SetVisible(Meter, _columns != DeepSeekColumns.Narrow && _line is { UsedPercent: >= 0 });
}
