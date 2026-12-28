using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One usage window on the detail page: its numbers, its bar and its use since the last reset.</summary>
public sealed partial class WindowCard : UserControl
{
    public WindowCard() => InitializeComponent();

    /// <param name="history">Null where nothing can be measured: the chart is left out.</param>
    public void Show(WindowLine line, UsageWindow window, BurndownSeries? history)
    {
        Header.Line = line;
        Meter.Show(line);
        Meter.ResetFromPercent = window.ResetFromUsedPercent;
        Meter.ResetDetectedAtUtc = window.ResetDetectedAtUtc;
        Views.DashboardFormat.SetVisible(History, history != null);
        if (history == null) return;
        History.Accent = line.Accent;
        History.Series = history;
    }

    public void Cleanup()
    {
        Meter.Cleanup();
        History.Cleanup();
    }
}
