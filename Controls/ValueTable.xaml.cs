using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>A few rows of name, value and detail whose columns line up ("Today  $24.30  5.9M tokens"). Rows keep their text blocks between updates.</summary>
public sealed partial class ValueTable : UserControl
{
    private readonly List<TextBlock[]> _rows = [];

    public ValueTable() => InitializeComponent();

    public void SetRows(IReadOnlyList<(string Name, string Value, string Note)> rows)
    {
        while (_rows.Count < rows.Count)
        {
            var cells = new[] { "NameStyle", "ValueStyle", "NoteStyle" }.Select(key => new TextBlock { Style = (Style)Resources[key] }).ToArray();
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var column = 0; column < cells.Length; column++)
            {
                Grid.SetRow(cells[column], _rows.Count);
                Grid.SetColumn(cells[column], column);
                Root.Children.Add(cells[column]);
            }
            _rows.Add(cells);
        }
        while (_rows.Count > rows.Count)
        {
            foreach (var cell in _rows[^1]) Root.Children.Remove(cell);
            _rows.RemoveAt(_rows.Count - 1);
            Root.RowDefinitions.RemoveAt(_rows.Count);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            DashboardFormat.SetText(_rows[i][0], rows[i].Name);
            DashboardFormat.SetText(_rows[i][1], rows[i].Value);
            DashboardFormat.SetText(_rows[i][2], rows[i].Note);
        }
    }
}
