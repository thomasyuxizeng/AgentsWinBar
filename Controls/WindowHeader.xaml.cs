using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>
/// The line over a usage bar, under the headings of a <see cref="WindowCaptions"/>. In the dashboard (<see cref="IsTable"/>) its columns are used now,
/// at the reset, how much of the time has passed (details only) and the time to the reset. The narrow flyout has the time to the reset and
/// the percent used, and before them the state when it matters now (<see cref="ChipRule"/>): a later forecast is on the bar only.
/// </summary>
public sealed partial class WindowHeader : UserControl
{
    private const double UsedWidth = 42, AtResetWidth = 90, ElapsedWidth = 46, ResetWidth = 52, Gap = 8;
    private const double NarrowResetWidth = 45, NarrowUsedWidth = 32, NarrowGap = 5, NarrowStateGap = 4, NarrowAfterStateGap = 9;

    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(nameof(Line), typeof(WindowLine), typeof(WindowHeader),
        new PropertyMetadata(null, static (d, e) =>
        {
            // The dashboard's clock sends a new line every tick; most say the same as before
            if (!Equals(e.OldValue, e.NewValue)) ((WindowHeader)d).Apply();
        }));

    public WindowLine? Line
    {
        get => (WindowLine?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    private bool _table;
    private bool _details;

    /// <summary>The dashboard's columns. Set once, in XAML.</summary>
    public bool IsTable
    {
        get => _table;
        set
        {
            _table = value;
            TitleText.FontSize = UsedText.FontSize = value ? 14 : 12;
            TitleText.FontWeight = value ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            // The dashboard has its chip in Needs attention
            AtReset.CanFill = !value;
            AtReset.Unfilled = StateEmphasis.Strong;
            ArrangeColumns();
            Apply();
        }
    }

    /// <summary>Adds the Elapsed column (dashboard details).</summary>
    public bool ShowDetails
    {
        get => _details;
        set { if (_details != value) { _details = value; ArrangeColumns(); } }
    }

    public WindowHeader()
    {
        InitializeComponent();
        ArrangeColumns();
        SizeChanged += (_, _) => LimitNarrowTexts();
    }

    private void ArrangeColumns()
    {
        Arrange(Root, _table, _details, UsedText, AtResetHost, ElapsedText, ResetText, showAtReset: true);
        // In the narrow row the note beside the name shortens before the name does
        TitleColumn.Width = _table ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        NoteColumn.Width = _table ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        LimitNarrowTexts();
    }

    /// <summary>
    /// The name and the time of a narrow row take their own width, whatever it is: a very long one ends in an ellipsis before it can push the
    /// percent out of the row.
    /// </summary>
    private void LimitNarrowTexts()
    {
        var room = ActualWidth - NarrowGap - NarrowUsedWidth - NarrowAfterStateGap;
        var limit = !_table && room > 0;
        TitleText.MaxWidth = TitleHost.MaxWidth = limit ? Math.Max(0, room - NarrowStateGap - NarrowResetWidth) : double.PositiveInfinity;
        ResetText.MaxWidth = limit ? room / 2 : double.PositiveInfinity;
    }

    /// <summary>One set of columns for rows and headings, so the numbers sit under their words. Each column's width includes the gap before it.</summary>
    internal static void Arrange(Grid grid, bool table, bool details, FrameworkElement used, FrameworkElement atReset, FrameworkElement elapsed,
        FrameworkElement reset, bool showAtReset)
    {
        grid.ColumnDefinitions.Clear();
        var star = new GridLength(1, GridUnitType.Star);
        // A narrow row's name keeps its full width, and its state gets what is left
        var nameFirst = !table && showAtReset;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = nameFirst ? GridLength.Auto : star });
        void Column(FrameworkElement element, double width, double gap, GridLength? own = null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = own ?? new GridLength(width + gap) });
            Grid.SetColumn(element, grid.ColumnDefinitions.Count - 1);
            element.Margin = new Thickness(gap, 0, 0, 0);
        }
        DashboardFormat.SetVisible(elapsed, table && details);
        DashboardFormat.SetVisible(atReset, showAtReset);
        if (table)
        {
            Column(used, UsedWidth, Gap);
            Column(atReset, AtResetWidth, Gap);
            if (details) Column(elapsed, ElapsedWidth, Gap);
            Column(reset, ResetWidth, Gap);
        }
        else
        {
            // A row's time takes only its own width, still ending under its heading: the state needs the rest
            if (nameFirst) Column(atReset, 0, NarrowStateGap, star);
            Column(reset, NarrowResetWidth, nameFirst ? NarrowAfterStateGap : NarrowGap, nameFirst ? GridLength.Auto : null);
            Column(used, NarrowUsedWidth, NarrowGap);
        }
    }

    private void Apply()
    {
        var line = Line ?? WindowLine.Empty;
        DashboardFormat.SetText(TitleText, line.Title);
        DashboardFormat.SetText(UsedText, line.Percent);
        BarColours.ShowState(UsedText, line);
        DashboardFormat.SetText(ElapsedText, line.Elapsed);
        DashboardFormat.SetText(ResetText, line.Reset);
        var matters = line.Emphasis != StateEmphasis.Plain;
        AtReset.Set(_table || matters ? new(line.Emphasis, line.AtReset) : null);
        // A narrow row has room for one of them, and the warning matters more
        var note = !_table && line.Note.Length > 0;
        DashboardFormat.SetText(EarlyText, note ? line.Note : "Reset early");
        DashboardFormat.SetVisible(EarlyText, (line.ResetEarly || note) && (_table || !matters));
        ToolTipService.SetToolTip(Root, line.Tip.Length > 0 ? line.Tip : null);
        AutomationProperties.SetName(this, line.Tip.Replace("\n", ". "));
    }
}
