using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>The DeepSeek routes chosen for the flyout, under its provider cards. Rows are reused in place.</summary>
public sealed partial class DeepSeekFlyoutCard : UserControl
{
    private readonly List<(StackPanel Panel, WindowHeader Header, UsageMeter Meter, TextBlock Counts)> _rows = [];

    public event EventHandler? DashboardRequested;

    public bool HasRows => _rows.Count > 0;

    public DeepSeekFlyoutCard()
    {
        InitializeComponent();
        Logo.Data = ProviderIcons.GetGeometry(DeepSeekMini.Id);
    }

    /// <summary>Shows the reading as of now; hides the card when there is nothing to show.</summary>
    public void Update(DeepSeekUsage? usage)
    {
        var lines = DeepSeekLine.For(usage, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        while (_rows.Count > lines.Count)
        {
            var gone = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            Rows.Children.Remove(gone.Panel);
            gone.Meter.Cleanup();
        }
        while (_rows.Count < lines.Count)
        {
            var row = (Panel: new StackPanel { Spacing = 4 }, Header: new WindowHeader(), Meter: new UsageMeter { Height = 8 },
                Counts: (TextBlock)((DataTemplate)Resources["CountsTemplate"]).LoadContent());
            row.Panel.Children.Add(row.Header);
            row.Panel.Children.Add(row.Meter);
            row.Panel.Children.Add(row.Counts);
            _rows.Add(row);
            Rows.Children.Add(row.Panel);
        }
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].ToWindowLine();
            _rows[i].Header.Line = line;
            // A bar only where the allowance is known, else what was counted
            var measured = lines[i].UsedPercent >= 0;
            DashboardFormat.SetVisible(_rows[i].Meter, measured);
            DashboardFormat.SetVisible(_rows[i].Counts, !measured);
            DashboardFormat.SetText(_rows[i].Counts, lines[i].CountsText);
            _rows[i].Meter.Percent = line.UsedPercent;
            _rows[i].Meter.TimePercent = line.TimePercent;
            _rows[i].Meter.Tip = line.BarTip;
        }
        AutomationProperties.SetName(CardButton, "DeepSeek. " + string.Join(". ", lines.Select(l => l.Tip.Replace("\n", ". "))));
        DashboardFormat.SetVisible(this, lines.Count > 0);
    }

    private void OnCardClicked(object sender, RoutedEventArgs e)
    {
        try { DashboardRequested?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { App.LogHandled("Opening the dashboard from the DeepSeek card failed", ex); }
    }
}
