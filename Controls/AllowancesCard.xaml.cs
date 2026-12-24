using AgentsWinBar.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>"Where to work next": every account's allowance in the order it is best used (see <see cref="AllowanceRanking"/>). Rows are reused in place.</summary>
public sealed partial class AllowancesCard : UserControl
{
    private const double CompactBelow = 620;
    private readonly List<AllowanceRow> _rows = [];
    private bool _compact;
    private bool _disposed;

    /// <summary>A row was clicked: the card to scroll to.</summary>
    public event EventHandler<string>? Opened;

    public AllowancesCard() => InitializeComponent();

    public void Update(IReadOnlyList<Allowance> allowances, DateTime nowUtc)
    {
        if (_disposed) return;
        while (_rows.Count > allowances.Count)
        {
            var gone = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            Rows.Children.Remove(gone);
            gone.Cleanup();
        }
        while (_rows.Count < allowances.Count)
        {
            var row = new AllowanceRow();
            row.SetCompact(_compact);
            row.Opened += OnOpened;
            _rows.Add(row);
            Rows.Children.Add(row);
        }
        for (var i = 0; i < allowances.Count; i++)
        {
            // Only an allowance that can be worked on is worth pointing at
            var useNext = i == 0 && allowances.Count > 1 && allowances[0].State == AllowanceState.Open && allowances[0].LeftPercent >= 1;
            _rows[i].Apply(allowances[i], useNext, nowUtc);
        }
    }

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var row in _rows) row.Cleanup();
        _rows.Clear();
        Rows.Children.Clear();
        Opened = null;
    }

    private void OnOpened(object? sender, string id) => Opened?.Invoke(this, id);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            var compact = e.NewSize.Width < CompactBelow;
            if (compact == _compact) return;
            _compact = compact;
            NoteCaptionColumn.Width = compact ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
            NameCaptionColumn.Width = new GridLength(compact ? 156 : 148);
            Captions.Margin = new Thickness(0, 0, compact ? -12 : 0, 0);
            foreach (var row in _rows) row.SetCompact(compact);
        }
        catch (Exception ex) { App.LogHandled("Dashboard allowances layout failed", ex); }
    }
}
