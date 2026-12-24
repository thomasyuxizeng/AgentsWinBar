using AgentsWinBar.Views;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>The headings over a list of usage windows, in the same columns as its <see cref="WindowHeader"/> rows.</summary>
public sealed partial class WindowCaptions : UserControl
{
    private bool _table;
    private bool _details;

    public WindowCaptions()
    {
        InitializeComponent();
        Arrange();
    }

    /// <summary>The dashboard's columns instead of the narrow flyout's.</summary>
    public bool IsTable
    {
        get => _table;
        set { if (_table != value) { _table = value; Arrange(); } }
    }

    /// <summary>Adds the Elapsed column (dashboard details).</summary>
    public bool ShowDetails
    {
        get => _details;
        set { if (_details != value) { _details = value; Arrange(); } }
    }

    /// <summary>What the list is ("Claude and GPT models"); empty when that is already said.</summary>
    public string Title
    {
        get => TitleText.Text;
        set => DashboardFormat.SetText(TitleText, value);
    }

    private void Arrange() => WindowHeader.Arrange(Root, _table, _details, UsedText, AtResetText, ElapsedText, ResetText, showAtReset: _table);
}
