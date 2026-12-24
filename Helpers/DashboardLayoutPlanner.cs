using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>A card in a dashboard column: its provider or account key and whether the owner hid it.</summary>
public sealed record DashboardCardSlot(string Id, bool Hidden);

/// <summary>
/// Where each dashboard card goes, from <see cref="DashboardViewSettings"/> and the cards that exist right now. By default
/// each provider has its own column, left to right Claude, Codex, Gemini, with the provider's accounts stacked in it (main
/// first). The owner can move, hide and re-column cards; a card the saved layout does not know (a new account) goes under
/// its provider's other cards. No WinUI types, so it is unit tested; the page only draws the result.
/// </summary>
public static class DashboardLayoutPlanner
{
    /// <summary>"claude:work" is a Claude card: the provider part of a card key, lower case.</summary>
    public static string BaseProvider(string id)
    {
        var separator = id.IndexOf(':');
        return (separator > 0 ? id[..separator] : id).Trim().ToLowerInvariant();
    }

    /// <summary>Left to right: Claude, Codex, Gemini (agy), then anything else.</summary>
    public static int ProviderRank(string provider) => provider switch
    {
        "claude" => 0,
        "codex" => 1,
        "gemini" => 2,
        _ => 3
    };

    /// <summary>
    /// The layout's columns, each top to bottom, hidden cards included (flagged). <paramref name="cardIds"/> are the cards
    /// that exist now, main account before its provider's other accounts. Saved cards that no longer exist are skipped.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<DashboardCardSlot>> Columns(DashboardViewSettings? view, IReadOnlyList<string> cardIds) =>
        Build(view, cardIds);

    private static List<List<DashboardCardSlot>> Build(DashboardViewSettings? view, IReadOnlyList<string> cardIds)
    {
        var present = (cardIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var providers = present.Select(BaseProvider).Distinct().OrderBy(ProviderRank).ThenBy(p => p, StringComparer.Ordinal).ToList();
        var requested = view?.Columns ?? DashboardViewSettings.AutoColumns;
        var count = requested is > 0 and <= DashboardViewSettings.MaxColumns ? requested : Math.Max(1, providers.Count);
        var columns = Enumerable.Range(0, count).Select(_ => new List<DashboardCardSlot>()).ToList();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presentSet = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);

        foreach (var saved in view?.Cards ?? [])
        {
            if (saved == null || string.IsNullOrWhiteSpace(saved.Id) || !presentSet.Contains(saved.Id) || !placed.Add(saved.Id)) continue;
            var id = present.First(p => string.Equals(p, saved.Id, StringComparison.OrdinalIgnoreCase));
            columns[Math.Clamp(saved.Column, 0, count - 1)].Add(new DashboardCardSlot(id, saved.Hidden));
        }

        foreach (var id in present.Where(id => !placed.Contains(id)))
        {
            var provider = BaseProvider(id);
            // Under the provider's last card wherever the owner put it, else at the bottom of the provider's column
            var (column, index) = LastOf(columns, provider);
            if (column >= 0) columns[column].Insert(index + 1, new DashboardCardSlot(id, false));
            else columns[Math.Min(providers.IndexOf(provider), count - 1)].Add(new DashboardCardSlot(id, false));
            placed.Add(id);
        }
        return columns;
    }

    private static (int Column, int Index) LastOf(List<List<DashboardCardSlot>> columns, string provider)
    {
        for (var c = columns.Count - 1; c >= 0; c--)
        {
            for (var i = columns[c].Count - 1; i >= 0; i--)
            {
                if (BaseProvider(columns[c][i].Id) == provider) return (c, i);
            }
        }
        return (-1, -1);
    }

    /// <summary>
    /// The columns to draw when only <paramref name="fit"/> columns fit the window. Hidden cards and empty columns are
    /// left out. With room for every column each keeps its own; otherwise each layout column moves as one block (a
    /// provider's accounts stay together) into the currently shortest drawn column, by <paramref name="height"/>.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Fit(IReadOnlyList<IReadOnlyList<DashboardCardSlot>> layout, int fit,
        Func<string, double>? height = null)
    {
        var blocks = (layout ?? []).Select(column => column.Where(s => !s.Hidden).Select(s => s.Id).ToList())
            .Where(column => column.Count > 0).ToList();
        if (blocks.Count == 0) return [];
        fit = Math.Max(1, fit);
        if (fit >= blocks.Count) return blocks;

        var drawn = Enumerable.Range(0, fit).Select(_ => new List<string>()).ToList();
        var heights = new double[fit];
        foreach (var block in blocks)
        {
            var shortest = 0;
            for (var c = 1; c < fit; c++) if (heights[c] < heights[shortest]) shortest = c;
            drawn[shortest].AddRange(block);
            heights[shortest] += block.Sum(id => Math.Max(0, height?.Invoke(id) ?? 1));
        }
        return drawn;
    }

    /// <summary>Moves a card to <paramref name="column"/> at <paramref name="index"/> (both clamped) and saves the whole arrangement.</summary>
    /// <returns>False when the card does not exist or would land where it already is.</returns>
    public static bool Move(DashboardViewSettings view, IReadOnlyList<string> cardIds, string id, int column, int index)
    {
        var columns = Build(view, cardIds);
        var (from, at) = Find(columns, id);
        if (from < 0) return false;
        column = Math.Clamp(column, 0, columns.Count - 1);
        var slot = columns[from][at];
        columns[from].RemoveAt(at);
        // An index counted with the card still in its old place moves up by one once it is taken out
        if (column == from && index > at) index--;
        index = Math.Clamp(index, 0, columns[column].Count);
        if (column == from && index == at)
        {
            columns[from].Insert(at, slot);
            return false;
        }
        columns[column].Insert(index, slot);
        Save(view, columns);
        return true;
    }

    /// <summary>
    /// Moves a card right above or below another one, wherever that one is: what a drop between two drawn cards means,
    /// also when hidden cards sit between them or a narrow window draws several columns as one.
    /// </summary>
    public static bool MoveBeside(DashboardViewSettings view, IReadOnlyList<string> cardIds, string id, string anchorId, bool below)
    {
        if (string.Equals(id, anchorId, StringComparison.OrdinalIgnoreCase)) return false;
        var (column, index) = Find(Build(view, cardIds), anchorId);
        return column >= 0 && Move(view, cardIds, id, column, below ? index + 1 : index);
    }

    /// <summary>Hides or shows a card. Hidden cards keep their place, so showing one puts it back where it was.</summary>
    public static bool SetHidden(DashboardViewSettings view, IReadOnlyList<string> cardIds, string id, bool hidden)
    {
        var columns = Build(view, cardIds);
        var (column, index) = Find(columns, id);
        if (column < 0 || columns[column][index].Hidden == hidden) return false;
        columns[column][index] = columns[column][index] with { Hidden = hidden };
        Save(view, columns);
        return true;
    }

    /// <summary>
    /// Sets how many columns the dashboard has (1 to <see cref="DashboardViewSettings.MaxColumns"/>). Cards in columns
    /// that go away move to the bottom of the new last column, in order; new columns start empty.
    /// </summary>
    public static bool SetColumnCount(DashboardViewSettings view, IReadOnlyList<string> cardIds, int count)
    {
        count = Math.Clamp(count, 1, DashboardViewSettings.MaxColumns);
        var columns = Build(view, cardIds);
        if (view.Columns == count && columns.Count == count) return false;
        for (var c = count; c < columns.Count; c++) columns[count - 1].AddRange(columns[c]);
        if (columns.Count > count) columns.RemoveRange(count, columns.Count - count);
        while (columns.Count < count) columns.Add([]);
        Save(view, columns);
        return true;
    }

    /// <summary>Back to one column per provider with nothing hidden. The cost period, spend split and plan prices are kept.</summary>
    public static bool Reset(DashboardViewSettings view)
    {
        if (view.IsDefaultLayout) return false;
        view.ShowAllowances = view.ShowSpend = view.ShowGraphs = true;
        view.Columns = DashboardViewSettings.AutoColumns;
        view.Cards = [];
        return true;
    }

    /// <summary>Where a card is in the layout's own columns, hidden cards counted; (-1, -1) when it does not exist.</summary>
    public static (int Column, int Index) Position(DashboardViewSettings? view, IReadOnlyList<string> cardIds, string id) => Find(Build(view, cardIds), id);

    private static (int Column, int Index) Find(List<List<DashboardCardSlot>> columns, string id)
    {
        for (var c = 0; c < columns.Count; c++)
        {
            var i = columns[c].FindIndex(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return (c, i);
        }
        return (-1, -1);
    }

    /// <summary>
    /// Writes the whole arrangement, with its column count fixed, so it no longer changes when a provider is switched on or
    /// off. Saved cards that do not exist right now are kept after the others, so an account removed and added back
    /// returns to its column.
    /// </summary>
    private static void Save(DashboardViewSettings view, List<List<DashboardCardSlot>> columns)
    {
        var cards = columns.SelectMany((column, c) => column.Select(s => new DashboardCardPlacement { Id = s.Id, Column = c, Hidden = s.Hidden }))
            .ToList();
        var shown = new HashSet<string>(cards.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
        cards.AddRange((view.Cards ?? []).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id) && !shown.Contains(c.Id))
            .Select(c => new DashboardCardPlacement { Id = c.Id, Column = Math.Min(c.Column, columns.Count - 1), Hidden = c.Hidden }));
        view.Columns = columns.Count;
        view.Cards = cards;
    }
}
