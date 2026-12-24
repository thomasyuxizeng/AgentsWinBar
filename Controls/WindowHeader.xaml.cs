using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>
/// The line over a usage bar: name, pace, time to the reset and percent used, the same everywhere. As a table row
/// (<see cref="IsTable"/>, the dashboard) its columns line up under <see cref="PaceWidth"/> and the like; in the narrow flyout the
/// columns take what they need and "↻" stands for the missing "Resets" heading.
/// </summary>
public sealed partial class WindowHeader : UserControl
{
    public const double PaceWidth = 102, ResetWidth = 54, UsedWidth = 42, Gap = 8;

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

    /// <summary>Fixed columns under the card's own headings. Set once, in XAML.</summary>
    public bool IsTable
    {
        get => _table;
        set
        {
            _table = value;
            PaceColumn.Width = value ? new GridLength(PaceWidth) : GridLength.Auto;
            ResetColumn.Width = value ? new GridLength(ResetWidth) : GridLength.Auto;
            UsedColumn.Width = value ? new GridLength(UsedWidth) : GridLength.Auto;
            Root.ColumnSpacing = value ? Gap : 6;
            TitleText.FontSize = UsedText.FontSize = value ? 14 : 12;
            TitleText.FontWeight = value ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            Apply();
        }
    }

    public WindowHeader() => InitializeComponent();

    private void Apply()
    {
        var line = Line ?? WindowLine.Empty;
        DashboardFormat.SetText(UsedText, line.Percent);
        DashboardFormat.SetText(ResetText, _table || line.Reset.Length == 0 ? line.Reset : $"↻ {line.Reset}");
        var warn = !_table && line.Mark == PaceMark.RunsOut;
        // Beside a warning there is no room for the whole word, and the end of the name ("5h") is what tells the rows apart
        DashboardFormat.SetText(TitleText, warn ? line.Title.Replace("External ", "Ext. ") : line.Title);
        // The full red bar and "100%" already say it in the narrow row
        Chip.Set(warn || !_table && line.Mark == PaceMark.AtLimit ? PaceMark.None : line.Mark, _table ? line.Pace : line.Pace.Replace("Reset early", "Early"));
        DashboardFormat.SetVisible(Warning, warn);
        if (warn) DashboardFormat.SetText(WarningText, line.Pace.Replace("Out in ", string.Empty));
        var heading = _table && line.Mark == PaceMark.Heading;
        DashboardFormat.SetVisible(PaceText, heading);
        if (heading) DashboardFormat.SetText(PaceText, line.Pace);
        ToolTipService.SetToolTip(Root, line.Tip.Length > 0 ? line.Tip : null);
        AutomationProperties.SetName(this, line.Tip.Replace("\n", ". "));
    }
}
