using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>How many of the DeepSeek card's columns there is room for.</summary>
internal enum DeepSeekColumns { Wide, Medium, Narrow }

/// <summary>The DeepSeek routes, one line for each of their windows (<see cref="DeepSeekLine"/>). Rows are reused in place.</summary>
public sealed partial class DeepSeekCard : UserControl
{
    private const double MediumBelow = 960, NarrowBelow = 640;
    private readonly List<DeepSeekRow> _rows = [];
    private DeepSeekUsage? _usage;
    private DeepSeekColumns _columns;
    private bool _disposed;

    public DeepSeekCard()
    {
        InitializeComponent();
        Logo.Data = ProviderIcons.GetGeometry(DeepSeekMini.Id);
        SetCaptionColumns();
    }

    /// <summary>Shows the reading as of now, which can be later than it was made; hides the card when there is nothing on record.</summary>
    public void Update(DeepSeekUsage? usage)
    {
        if (_disposed) return;
        _usage = usage;
        var lines = DeepSeekLine.For(usage, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        while (_rows.Count > lines.Count)
        {
            var gone = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            Rows.Children.Remove(gone);
            gone.Cleanup();
        }
        while (_rows.Count < lines.Count)
        {
            var row = new DeepSeekRow();
            row.SetColumns(_columns);
            _rows.Add(row);
            Rows.Children.Add(row);
        }
        for (var i = 0; i < lines.Count; i++) _rows[i].Apply(lines[i]);
        if (usage != null)
        {
            var tip = $"Read {DashboardFormat.Ago(usage.AsOfUtc.UtcDateTime)} from the records on this PC";
            if (!string.Equals(ToolTipService.GetToolTip(Title) as string, tip, StringComparison.Ordinal)) ToolTipService.SetToolTip(Title, tip);
        }
        DashboardFormat.SetVisible(this, lines.Count > 0);
    }

    public void RefreshTimes() => Update(_usage);

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var row in _rows) row.Cleanup();
        _rows.Clear();
        Rows.Children.Clear();
        _usage = null;
    }

    /// <summary>
    /// The same columns for the rows and their captions, in this order: name, window, bar, used, allowance, requests, tokens, resets in, blocked until.
    /// What a smaller card leaves out is in the row's tooltip.
    /// </summary>
    internal static void SetColumns(Grid grid, DeepSeekColumns columns, params FrameworkElement[] cells)
    {
        const double fill = 0, hidden = -1;
        double[] widths = columns switch
        {
            // The bars start where those of "Where to work next" do
            DeepSeekColumns.Wide => [174, 52, fill, 60, 112, 60, 60, 60, 136],
            DeepSeekColumns.Medium => [150, 52, fill, 56, hidden, hidden, 56, 56, 136],
            _ => [fill, 52, hidden, 56, hidden, hidden, hidden, 56, 132]
        };
        grid.ColumnSpacing = columns == DeepSeekColumns.Wide ? 12 : 8;
        grid.ColumnDefinitions.Clear();
        for (var i = 0; i < cells.Length; i++)
        {
            DashboardFormat.SetVisible(cells[i], widths[i] != hidden);
            if (widths[i] == hidden) continue;
            Grid.SetColumn(cells[i], grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = widths[i] == fill ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]) });
        }
    }

    private void SetCaptionColumns()
    {
        SetColumns(Captions, _columns, Title, WindowCaption, MeterCaption, UsedCaption, AllowanceCaption, RequestsCaption, TokensCaption,
            ResetCaption, BlockedCaption);
        Grid.SetColumn(CountedGroup, Grid.GetColumn(RequestsCaption));
        var grouped = _columns == DeepSeekColumns.Wide;
        DashboardFormat.SetVisible(CountedGroup, grouped);
        // The title is always on the card's first line
        Grid.SetRow(Title, grouped ? 0 : 1);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            var columns = e.NewSize.Width < NarrowBelow ? DeepSeekColumns.Narrow : e.NewSize.Width < MediumBelow ? DeepSeekColumns.Medium : DeepSeekColumns.Wide;
            if (columns == _columns) return;
            _columns = columns;
            SetCaptionColumns();
            foreach (var row in _rows) row.SetColumns(columns);
        }
        catch (Exception ex) { App.LogHandled("Dashboard DeepSeek layout failed", ex); }
    }
}
