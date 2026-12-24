using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>
/// What an account has beside its usage windows: a monthly spend or credit limit, and its banked resets. Stands under the windows and takes no
/// room when there is neither. Its rows are updated in place, so it can be shown again on every clock tick.
/// </summary>
public sealed partial class AccountLimitsView : UserControl
{
    private sealed record ResetRow(TextBlock Name, TextBlock Count, StateText Expiry, Border Hover)
    {
        public BankedResetLine? Shown { get; set; }
    }

    private readonly List<ResetRow> _rows = [];
    private WindowLine? _spend;
    private bool _table;

    public AccountLimitsView()
    {
        InitializeComponent();
        Arrange();
    }

    /// <summary>The dashboard's columns and spacing instead of the narrow flyout's. Set once, in XAML.</summary>
    public bool IsTable
    {
        get => _table;
        set { _table = value; SpendHeader.IsTable = value; Arrange(); }
    }

    /// <summary>Adds the Elapsed column, as in the windows' rows above (dashboard details).</summary>
    public bool ShowDetails
    {
        get => SpendHeader.ShowDetails;
        set => SpendHeader.ShowDetails = value;
    }

    private void Arrange()
    {
        Root.Spacing = _table ? 14 : 10;
        SpendRow.Spacing = _table ? 5 : 4;
    }

    /// <param name="oldReadingUtc">When the numbers were read, if they could not be refreshed since.</param>
    /// <returns>Whether there is anything to show.</returns>
    public bool Show(SpendLimit? limit, BankedResets? resets, DateTime nowUtc, DateTime? oldReadingUtc)
    {
        var spend = WindowLine.For(limit, nowUtc, oldReadingUtc);
        if (spend != null && spend != _spend)
        {
            SpendHeader.Line = spend;
            SpendMeter.Show(spend);
            DashboardFormat.SetText(SpendNote, spend.Note);
            // The narrow row has the amounts beside its name
            DashboardFormat.SetVisible(SpendNote, _table && spend.Note.Length > 0);
        }
        _spend = spend;
        DashboardFormat.SetVisible(SpendRow, spend != null);

        var lines = BankedResetLine.For(resets, nowUtc, oldReadingUtc != null);
        ShowResets(lines);
        DashboardFormat.SetVisible(Resets, lines.Count > 0);
        var any = spend != null || lines.Count > 0;
        DashboardFormat.SetVisible(this, any);
        return any;
    }

    private void ShowResets(IReadOnlyList<BankedResetLine> lines)
    {
        while (_rows.Count < lines.Count) AddRow();
        while (_rows.Count > lines.Count)
        {
            var last = _rows[^1];
            foreach (var cell in new UIElement[] { last.Name, last.Count, last.Expiry, last.Hover }) Resets.Children.Remove(cell);
            _rows.RemoveAt(_rows.Count - 1);
            Resets.RowDefinitions.RemoveAt(_rows.Count);
        }
        for (var i = 0; i < lines.Count; i++)
        {
            var (row, line) = (_rows[i], lines[i]);
            if (row.Shown is { } shown && shown with { MinutesLeft = line.MinutesLeft } == line) continue;
            row.Shown = line;
            DashboardFormat.SetText(row.Name, line.Name);
            DashboardFormat.SetText(row.Count, line.Count);
            row.Expiry.Set(line.Expiry.Length > 0 ? new(line.Emphasis, line.Expiry) : null);
            ToolTipService.SetToolTip(row.Hover, line.Tip);
            AutomationProperties.SetName(row.Name, line.Tip.Replace("\n", ". "));
        }
    }

    private void AddRow()
    {
        TextBlock Quiet() => new() { Style = (Style)Resources["QuietStyle"], VerticalAlignment = VerticalAlignment.Center };
        var row = new ResetRow(Quiet(), Quiet(),
            // The dashboard has its chip in Needs attention
            new StateText { CanFill = !_table, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
            // Over the whole line, so its tooltip is there between the words too
            new Border { Background = DashboardFormat.TransparentBrush });
        Resets.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var column = 0;
        foreach (var cell in new FrameworkElement[] { row.Name, row.Count, row.Expiry })
        {
            Grid.SetRow(cell, _rows.Count);
            Grid.SetColumn(cell, column++);
            Resets.Children.Add(cell);
        }
        Grid.SetRow(row.Hover, _rows.Count);
        Grid.SetColumnSpan(row.Hover, 3);
        Resets.Children.Add(row.Hover);
        // The name says the whole line; its parts would only repeat it
        AutomationProperties.SetAccessibilityView(row.Count, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(row.Expiry, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _rows.Add(row);
    }

    public void Cleanup() => SpendMeter.Cleanup();
}
