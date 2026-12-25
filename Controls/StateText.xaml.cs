using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Controls;

/// <summary>A state in a few words ("Out in 32m", "At limit"), as text or as a filled chip: <see cref="ChipRule"/> decides which.</summary>
public sealed partial class StateText : UserControl
{
    private static SolidColorBrush? _chipBrush;
    private StateEmphasis? _shown;

    public StateText() => InitializeComponent();

    /// <summary>False where the same state already has its chip elsewhere on the screen: it is text here (<see cref="Unfilled"/>).</summary>
    public bool CanFill { get; set; } = true;

    /// <summary>What a chip becomes where it cannot be filled.</summary>
    public StateEmphasis Unfilled { get; set; } = StateEmphasis.Caution;

    /// <summary>The state in one, for a template.</summary>
    public StateLabel State
    {
        get => new(_shown ?? StateEmphasis.Plain, Label.Text);
        set => Set(value);
    }

    /// <summary>Shows the state; null hides it.</summary>
    public void Set(StateLabel? state)
    {
        DashboardFormat.SetVisible(this, state is { Text.Length: > 0 });
        if (state == null) return;
        DashboardFormat.SetText(Label, state.Text);
        var emphasis = state.Emphasis == StateEmphasis.Chip && !CanFill ? Unfilled : state.Emphasis;
        if (_shown == emphasis) return;
        _shown = emphasis;
        var chip = emphasis == StateEmphasis.Chip;
        Back.Background = chip ? _chipBrush ??= new SolidColorBrush(BarColours.Level(1)) : null;
        Back.Padding = chip ? new Thickness(7, 1, 7, 2) : new Thickness(0);
        // Into the line's own spacing: a row does not grow when its state becomes a chip
        Back.Margin = chip ? new Thickness(0, -2, 0, -1) : new Thickness(0);
        BarColours.Emphasise(Label, emphasis, quiet: true);
    }
}
