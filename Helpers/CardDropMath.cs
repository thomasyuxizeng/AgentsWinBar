namespace AgentsWinBar.Helpers;

/// <summary>A card on screen while another is dragged: its key and vertical extent.</summary>
public readonly record struct DropCard(string Id, double Top, double Bottom);

/// <summary>
/// A column on screen while a card is dragged: its horizontal extent, where its first card would start, its cards top to bottom, and
/// where it ends when another column can be underneath it.
/// </summary>
public sealed record DropColumn(double Left, double Right, double Top, IReadOnlyList<DropCard> Cards, double Bottom = double.PositiveInfinity);

/// <summary>
/// Where a card would land: next to <paramref name="AnchorId"/> (above or <paramref name="Below"/> it), or into the empty column
/// <paramref name="Column"/> when there is no anchor. <paramref name="LineY"/> is where the insertion line goes.
/// </summary>
public readonly record struct DropSpot(int Column, string? AnchorId, bool Below, double LineY);

/// <summary>Works out where a dragged card would land. No WinUI types, so it is unit tested; the page draws the line and moves the card.</summary>
public static class CardDropMath
{
    /// <summary>
    /// The spot for the pointer at (<paramref name="x"/>, <paramref name="y"/>): the nearest column sideways (of two
    /// underneath each other, the one nearest up or down), then above the first
    /// card whose middle is below the pointer, else below the last. Null when there is no column, or when the card
    /// (<paramref name="draggedId"/>) would land where it already is.
    /// </summary>
    public static DropSpot? Find(IReadOnlyList<DropColumn> columns, double x, double y, string draggedId, double gap)
    {
        if (columns == null || columns.Count == 0 || !double.IsFinite(x) || !double.IsFinite(y)) return null;
        var nearest = 0;
        for (var c = 1; c < columns.Count; c++)
        {
            var closer = Distance(columns[c], x).CompareTo(Distance(columns[nearest], x));
            if (closer < 0 || closer == 0 && Above(columns[c], y) < Above(columns[nearest], y)) nearest = c;
        }
        var cards = columns[nearest].Cards;
        if (cards.Count == 0) return new DropSpot(nearest, null, false, columns[nearest].Top);

        var index = 0;
        while (index < cards.Count && y >= (cards[index].Top + cards[index].Bottom) / 2) index++;
        // Right above or below itself is where it already is
        if (index < cards.Count && Same(cards[index].Id, draggedId) || index > 0 && Same(cards[index - 1].Id, draggedId)) return null;
        return index < cards.Count
            ? new DropSpot(nearest, cards[index].Id, false, cards[index].Top - gap / 2)
            : new DropSpot(nearest, cards[^1].Id, true, cards[^1].Bottom + gap / 2);
    }

    private static double Distance(DropColumn column, double x) => x < column.Left ? column.Left - x : x > column.Right ? x - column.Right : 0;
    private static double Above(DropColumn column, double y) => y < column.Top ? column.Top - y : y > column.Bottom ? y - column.Bottom : 0;
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
