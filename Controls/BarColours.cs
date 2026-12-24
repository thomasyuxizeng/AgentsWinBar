using AgentsWinBar.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AgentsWinBar.Controls;

/// <summary>
/// The colour of every usage bar and chart, on every screen. A window with a colour of its own (Fable orange, External orange to green)
/// keeps it whatever is used: its chip and its number say the state. Every other bar is blue, amber or red (<see cref="UsageThresholds.Level"/>).
/// </summary>
internal static class BarColours
{
    private const byte ForecastAlpha = 0x66;
    private static readonly Color ClaudeOrange = Color.FromArgb(255, 0xD9, 0x77, 0x57);
    private static readonly Color OpenAiTeal = Color.FromArgb(255, 0x10, 0xA3, 0x7F);

    // Shared by every bar on the UI thread, so an update in place keeps the same brush
    private static readonly Dictionary<(WindowAccent Accent, int Level, bool Forecast), Brush> Brushes = [];

    public static Color Level(int level) => level switch
    {
        2 => Color.FromArgb(255, 232, 17, 35),
        1 => Color.FromArgb(255, 255, 185, 0),
        _ => Color.FromArgb(255, 0, 120, 212)
    };

    /// <summary>What is used now.</summary>
    public static Brush Used(WindowAccent accent, int level) => Get(accent, level, forecast: false);

    /// <summary>What this pace adds by the reset: the same colour, pale.</summary>
    public static Brush Forecast(WindowAccent accent, int level) => Get(accent, level, forecast: true);

    /// <summary>One plain colour where a gradient cannot show (a dot, a dashed line): the one its bar ends in.</summary>
    public static Brush End(WindowAccent accent, int level) =>
        accent == WindowAccent.ClaudeAndOpenAi ? _sharedPoolEnd ??= new SolidColorBrush(OpenAiTeal) : Get(accent, level, forecast: false);
    private static SolidColorBrush? _sharedPoolEnd;

    /// <summary>A Used number beside a bar that keeps its own colour carries the state instead: amber or red, readable in both themes.</summary>
    public static void ShowState(TextBlock number, WindowLine line)
    {
        var level = WindowAccents.KeepsColour(line.Accent) ? UsageThresholds.Level(line.UsedPercent, line.RunsOut) : 0;
        var style = level == 0 ? null : (Style)Application.Current.Resources[level == 2 ? "UsedCriticalStyle" : "UsedCautionStyle"];
        if (!ReferenceEquals(number.Style, style)) number.Style = style;
    }

    private static Brush Get(WindowAccent accent, int level, bool forecast)
    {
        var key = WindowAccents.KeepsColour(accent) ? (accent, 0, forecast) : (WindowAccent.None, level, forecast);
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        var alpha = forecast ? ForecastAlpha : (byte)255;
        return Brushes[key] = accent switch
        {
            WindowAccent.Claude => new SolidColorBrush(ClaudeOrange with { A = alpha }),
            WindowAccent.ClaudeAndOpenAi => ClaudeToOpenAi(alpha),
            _ => new SolidColorBrush(Level(level) with { A = alpha })
        };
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
