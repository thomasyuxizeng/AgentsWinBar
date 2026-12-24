using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AgentsWinBar.Controls;

/// <summary>A state in two or three words ("Out in 5m", "At limit"), tinted by how urgent it is. The same chip on every screen.</summary>
public sealed partial class StateChip : UserControl
{
    private PaceMark _mark = PaceMark.None;

    public StateChip() => InitializeComponent();

    /// <summary>Less padding, for the flyout's narrow rows.</summary>
    public bool IsNarrow { set => Back.Padding = value ? new Microsoft.UI.Xaml.Thickness(3, 0, 3, 1) : new Microsoft.UI.Xaml.Thickness(6, 0, 6, 1); }

    /// <summary>The state and its text in one, for a template.</summary>
    public ChipState State
    {
        get => new(_mark, Label.Text);
        set => Set(value.Mark, value.Text);
    }

    /// <summary>Shows the state, or hides the chip for one that is only a number or nothing.</summary>
    public void Set(PaceMark mark, string text)
    {
        var visible = mark is PaceMark.AtLimit or PaceMark.RunsOut or PaceMark.ResetEarly && text.Length > 0;
        DashboardFormat.SetVisible(this, visible);
        if (!visible) return;
        DashboardFormat.SetText(Label, text);
        if (_mark == mark && Back.Background != null) return;
        _mark = mark;
        Back.Background = new SolidColorBrush(mark switch
        {
            PaceMark.AtLimit => Color.FromArgb(0x66, 232, 17, 35),
            PaceMark.RunsOut => Color.FromArgb(0x59, 255, 185, 0),
            _ => Color.FromArgb(0x59, 16, 163, 127)
        });
    }
}
