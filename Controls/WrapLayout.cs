using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AgentsWinBar.Controls;

/// <summary>
/// Lays an ItemsRepeater's items out one after another at their own width, on as many rows as they need. Not one of the built-in
/// layouts: UniformGridLayout's native measure threw DivideByZeroException while the dashboard window was resized, which crashed the app.
/// </summary>
public sealed partial class WrapLayout : NonVirtualizingLayout
{
    public double ColumnSpacing { get; set; }
    public double RowSpacing { get; set; }

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        foreach (var child in context.Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Place(context, availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        Place(context, finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Place(NonVirtualizingLayoutContext context, double width, bool arrange)
    {
        double x = 0, y = 0, row = 0, widest = 0;
        foreach (var child in context.Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                x = 0;
                y += row + RowSpacing;
                row = 0;
            }
            if (arrange) child.Arrange(new Rect(x, y, size.Width, size.Height));
            widest = Math.Max(widest, x + size.Width);
            row = Math.Max(row, size.Height);
            x += size.Width + ColumnSpacing;
        }
        return new Size(widest, y + row);
    }
}
