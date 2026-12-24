using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AgentsWinBar.Controls;

/// <summary>Values written into a chart, at the points they belong to.</summary>
internal static class ChartLabels
{
    /// <summary>The strip kept free above a chart's top line for the values that stand on it.</summary>
    public const double StripHeight = 19;

    /// <summary>Writes <paramref name="text"/> centred on <paramref name="x"/> with its foot at <paramref name="bottom"/>, inside 0 to <paramref name="width"/>
    /// and to the right of <paramref name="beside"/> when that stands at the same height.</summary>
    public static Rect Add(Canvas plot, Style style, string text, double x, double bottom, double width, Rect beside = default)
    {
        var (label, size) = Create(style, text);
        var top = Math.Max(0, bottom - size.Height);
        var left = Math.Clamp(x - size.Width / 2, 0, Math.Max(0, width - size.Width));
        if (beside.Width > 0 && top < beside.Y + beside.Height && beside.Y < top + size.Height && left < beside.X + beside.Width + 5 && left + size.Width > beside.X)
            left = beside.X + beside.Width + 5;
        var at = new Rect(left, top, size.Width, size.Height);
        Place(plot, label, at);
        return at;
    }

    /// <summary>Writes <paramref name="text"/> to the right of <paramref name="left"/>, centred on <paramref name="y"/>.</summary>
    public static void AddBeside(Canvas plot, Style style, string text, double left, double y, double height)
    {
        var (label, size) = Create(style, text);
        Place(plot, label, new Rect(left, Math.Clamp(y - size.Height / 2, 0, Math.Max(0, height - size.Height)), size.Width, size.Height));
    }

    /// <summary>"100%" at the left end of the top line, unless another value stands there.</summary>
    public static void AddLimit(Canvas plot, Style style, params Rect[] taken)
    {
        var (label, size) = Create(style, "100%");
        var at = new Rect(0, StripHeight - size.Height, size.Width, size.Height);
        foreach (var other in taken)
            if (other.X < at.X + at.Width + 6 && other.Y < at.Y + at.Height) return;
        Place(plot, label, at);
    }

    private static (TextBlock Label, Size Size) Create(Style style, string text)
    {
        var label = new TextBlock { Text = text, Style = style };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return (label, label.DesiredSize);
    }

    private static void Place(Canvas plot, TextBlock label, Rect at)
    {
        Canvas.SetLeft(label, at.X);
        Canvas.SetTop(label, at.Y);
        plot.Children.Add(label);
    }
}
