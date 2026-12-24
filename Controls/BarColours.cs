using AgentsWinBar.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AgentsWinBar.Controls;

/// <summary>
/// The colour of every usage bar and chart, on every screen. A window with a colour of its own (Fable orange, External orange to green)
/// keeps it whatever is used: its number says the state. Every other bar turns amber and red (<see cref="UsageThresholds.Level"/>).
/// </summary>
internal static class BarColours
{
    // Soft, translucent lavender for the time-passed layer of the main bars: distinct from the blue/amber/red
    // usage colours but blends into the empty track, so it reads as a quiet background hint
    private static readonly Color MainTimeColor = Color.FromArgb(0x58, 0xA9, 0x9D, 0xEE);
    private const byte AccentTimeAlpha = 0x88;
    private static readonly Color ClaudeOrange = Color.FromArgb(255, 0xD9, 0x77, 0x57);
    private static readonly Color OpenAiTeal = Color.FromArgb(255, 0x10, 0xA3, 0x7F);

    // Shared by every bar on the UI thread, so an update in place keeps the same brush
    private static readonly Dictionary<(WindowAccent Accent, int Level), Brush> UsedBrushes = [];
    private static readonly Dictionary<WindowAccent, Brush> TimeBrushes = [];

    public static Color Level(int level) => level switch
    {
        2 => Color.FromArgb(255, 232, 17, 35),
        1 => Color.FromArgb(255, 255, 185, 0),
        _ => Color.FromArgb(255, 0, 120, 212)
    };

    /// <summary>What is used now. <paramref name="stateFirst"/>: amber and red replace a window's own colour too.</summary>
    public static Brush Used(WindowAccent accent, int level, bool stateFirst = false)
    {
        var key = level > 0 && (stateFirst || !WindowAccents.KeepsColour(accent)) ? (WindowAccent.None, level) : (accent, 0);
        if (UsedBrushes.TryGetValue(key, out var brush)) return brush;
        return UsedBrushes[key] = key.Item1 switch
        {
            WindowAccent.Claude => new SolidColorBrush(ClaudeOrange),
            WindowAccent.OpenAi or WindowAccent.Other => new SolidColorBrush(OpenAiTeal),
            WindowAccent.ClaudeAndOpenAi => ClaudeToOpenAi(255),
            _ => new SolidColorBrush(Level(level))
        };
    }

    /// <summary>
    /// The translucent time-passed layer: lavender on the main bars, and a faded version of the provider's
    /// colour on the extra bars, so e.g. a Fable bar looks orange even before any usage fills it.
    /// </summary>
    public static Brush Time(WindowAccent accent)
    {
        if (TimeBrushes.TryGetValue(accent, out var brush)) return brush;
        return TimeBrushes[accent] = accent switch
        {
            WindowAccent.Claude => new SolidColorBrush(ClaudeOrange with { A = AccentTimeAlpha }),
            WindowAccent.OpenAi or WindowAccent.Other => new SolidColorBrush(OpenAiTeal with { A = AccentTimeAlpha }),
            WindowAccent.ClaudeAndOpenAi => ClaudeToOpenAi(AccentTimeAlpha),
            _ => new SolidColorBrush(MainTimeColor)
        };
    }

    /// <summary>One plain colour where a gradient cannot show (a dot, a dashed line): the one its bar ends in.</summary>
    public static Brush End(WindowAccent accent, int level) =>
        accent == WindowAccent.ClaudeAndOpenAi ? _sharedPoolEnd ??= new SolidColorBrush(OpenAiTeal) : Used(accent, level);
    private static SolidColorBrush? _sharedPoolEnd;

    /// <summary>A Used number beside a bar that keeps its own colour carries the state instead: amber or red, readable in both themes.</summary>
    public static void ShowState(TextBlock number, WindowLine line)
    {
        var level = WindowAccents.KeepsColour(line.Accent) ? UsageThresholds.Level(line.UsedPercent, line.Mark != PaceMark.Locked && line.Emphasis != StateEmphasis.Plain) : 0;
        Emphasise(number, Emphasis(level));
    }

    /// <summary>A level of use as text: red, amber or ordinary.</summary>
    public static StateEmphasis Emphasis(int level) => level switch { 2 => StateEmphasis.Critical, 1 => StateEmphasis.Caution, _ => StateEmphasis.Plain };

    /// <summary>Colours a text by its state, readable in both themes. <paramref name="quiet"/>: ordinary text is the secondary grey, not the primary.</summary>
    public static void Emphasise(TextBlock text, StateEmphasis emphasis, bool quiet = false)
    {
        var key = emphasis switch
        {
            StateEmphasis.Chip => "StateChipStyle",
            StateEmphasis.Critical => "UsedCriticalStyle",
            StateEmphasis.Caution => "UsedCautionStyle",
            _ => quiet ? "StateQuietStyle" : null
        };
        var style = key == null ? null : (Style)Application.Current.Resources[key];
        if (!ReferenceEquals(text.Style, style)) text.Style = style;
    }

    /// <summary>
    /// Orange (Claude) to teal (OpenAI), for a pool shared by Claude and GPT models. Orange and teal are
    /// near-opposites, so blending them directly passes through muddy brown-grey. The gradient is steered
    /// around that by bridging colours that follow the hue wheel the long way (orange, gold, fresh green,
    /// OpenAI green) at a matching richness, so the whole bar stays clean.
    /// </summary>
    private static LinearGradientBrush ClaudeToOpenAi(byte alpha)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.5), EndPoint = new Windows.Foundation.Point(1, 0.5) };
        brush.GradientStops.Add(new GradientStop { Color = ClaudeOrange with { A = alpha }, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(alpha, 0xD2, 0xA2, 0x4C), Offset = 0.34 });   // gold
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(alpha, 0x4D, 0xAE, 0x75), Offset = 0.67 });   // fresh green
        brush.GradientStops.Add(new GradientStop { Color = OpenAiTeal with { A = alpha }, Offset = 1 });
        return brush;
    }
}
