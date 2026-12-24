using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>One problem as a row: a title, a short fact and what to do about it ("Signed out  [Sign in]"). The rest is in the tooltip.</summary>
public sealed partial class NoticeRow : UserControl
{
    /// <summary>Under this width the fact and the link go under the title.</summary>
    private const double NarrowBelow = 340;
    private string? _tip;
    private bool _narrow;
    private bool _wide;

    /// <summary>The button was clicked.</summary>
    public event EventHandler? ActionRequested;

    public NoticeRow() => InitializeComponent();

    public void Hide() => DashboardFormat.SetVisible(this, false);

    /// <param name="action">The button's text and its full name for screen readers; null for none.</param>
    /// <param name="wide">A long title takes the row's room and wraps; the fact then stands at the right.</param>
    public void Show(string title, string fact, string? tip = null, (string Text, string Name)? action = null, (string Text, Uri Uri)? link = null,
        bool critical = true, bool wide = false)
    {
        DashboardFormat.SetText(TitleText, title);
        DashboardFormat.SetText(FactText, fact);
        DashboardFormat.SetVisible(FactText, fact.Length > 0);
        _wide = wide;
        DashboardFormat.SetVisible(CriticalBack, critical);
        DashboardFormat.SetVisible(CriticalIcon, critical);
        DashboardFormat.SetVisible(CautionBack, !critical);
        DashboardFormat.SetVisible(CautionIcon, !critical);
        DashboardFormat.SetVisible(ActionButton, action != null);
        if (action is { } button && ActionButton.Content as string != button.Text)
        {
            ActionButton.Content = button.Text;
            AutomationProperties.SetName(ActionButton, button.Name);
        }
        DashboardFormat.SetVisible(Link, link != null);
        Arrange();
        if (link is { } page && Link.NavigateUri != page.Uri)
        {
            Link.Content = page.Text;
            Link.NavigateUri = page.Uri;
        }
        var full = string.IsNullOrWhiteSpace(tip) ? null : tip;
        if (_tip != full)
        {
            _tip = full;
            ToolTipService.SetToolTip(Root, full);
        }
        AutomationProperties.SetName(this, string.Join(". ", new[] { title, fact, full }.Where(t => !string.IsNullOrEmpty(t))));
        DashboardFormat.SetVisible(this, true);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowBelow;
        if (narrow == _narrow) return;
        _narrow = narrow;
        Arrange();
    }

    private void Arrange()
    {
        var titleFirst = _wide || _narrow;
        TitleColumn.Width = titleFirst ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        FactColumn.Width = titleFirst ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetColumnSpan(TitleText, !_narrow ? 1 : ActionButton.Visibility == Visibility.Visible ? 2 : 3);
        Grid.SetRow(FactText, _narrow ? 1 : 0);
        Grid.SetColumn(FactText, _narrow ? 1 : 2);
        Grid.SetRow(Link, _narrow ? 1 : 0);
        Grid.SetRowSpan(ActionButton, _narrow ? 2 : 1);
    }

    public void Cleanup()
    {
        Root.SizeChanged -= OnSizeChanged;
        ActionButton.Click -= OnActionClicked;
        ActionRequested = null;
        ToolTipService.SetToolTip(Root, null);
    }

    private void OnActionClicked(object sender, RoutedEventArgs e)
    {
        try { ActionRequested?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { App.LogHandled("Notice action failed", ex); }
    }
}
