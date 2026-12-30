using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// One row of the spend breakdown: a provider or a model, its cost in the period and its share of all of it.
/// <paramref name="PlanMultiple"/>: how many times the plan's price (for the same days) that use is worth, when that price is known.
/// <paramref name="FirstUse"/>: the day of the first use, when that is inside the period.
/// </summary>
public sealed record SpendRow(string Key, string ProviderId, string Name, decimal Cost, double Percent, double? PlanMultiple = null, DateOnly? FirstUse = null);

/// <summary>What the priced plans cost a month together and how many times that the period's use is worth at list prices.</summary>
public sealed record PlanValue(decimal MonthlyTotal, double Multiple);

/// <summary>One day of the spend chart: every provider's cost that day, in the given provider order.</summary>
public sealed record SpendDay(DateOnly Date, IReadOnlyList<decimal> Costs)
{
    public decimal Total => Costs.Sum();
}

/// <summary>
/// The dashboard's spend answers, computed only from what the snapshot already holds: where the period's spend went, how it compares
/// with the period before and what it is worth against the plans' prices (<see cref="AccountPricing"/>). No WinUI types, so it is unit tested; the page
/// only formats the results.
/// </summary>
public static class DashboardInsights
{
    /// <summary>Each provider's part of the period's estimated spend, largest first; empty when nothing was spent.</summary>
    public static IReadOnlyList<SpendRow> SpendByProvider(IReadOnlyList<DashboardProvider>? providers,
        IReadOnlyDictionary<string, decimal>? planPrices, DateOnly today)
    {
        var costs = (providers ?? []).Where(p => p?.Cost is { RangeCost: > 0 }).ToList();
        var total = costs.Sum(p => p.Cost!.RangeCost);
        if (total <= 0) return [];
        return costs.Select(p => new SpendRow(p.Id, p.Id, p.DisplayName, p.Cost!.RangeCost, Percent(p.Cost.RangeCost, total),
                Price(planPrices, p.Id) is { } price ? Multiple(p.Cost.RangeCost, price * CoveredDays(p.Cost, today)) : null, p.Cost.RangeFirstUse))
            .OrderByDescending(r => r.Cost).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Every provider's models by cost, the largest <paramref name="count"/>, the rest in one "Other models" row. Cost without a model
    /// (a reading that only had totals) also lands there, so the rows always add up to the period's spend. The largest model of a DeepSeek
    /// route keeps a row of its own: at its low prices it would otherwise never be seen.
    /// </summary>
    public static IReadOnlyList<SpendRow> SpendByModel(IReadOnlyList<DashboardProvider>? providers, int count)
    {
        var costs = (providers ?? []).Where(p => p?.Cost is { RangeCost: > 0 }).ToList();
        var total = costs.Sum(p => p.Cost!.RangeCost);
        if (total <= 0) return [];
        var models = costs.SelectMany(p => p.Cost!.TopModels.Where(m => m.Cost > 0)
                .Select(m => new SpendRow($"{p.Id}|{m.ModelName}", p.Id, ShortModel(p.Id, m.ModelName), m.Cost!.Value, Percent(m.Cost.Value, total))))
            .OrderByDescending(r => r.Cost).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
        var shown = models.Take(Math.Max(1, count)).ToList();
        shown.AddRange(models.Skip(shown.Count).Where(m => DeepSeekReadings.IsDeepSeek(m.ProviderId)).DistinctBy(m => m.ProviderId)
            .Where(m => shown.All(s => s.ProviderId != m.ProviderId)).ToList());
        var rest = total - shown.Sum(r => r.Cost);
        // Rounding can leave a fraction of a cent; that is not another model
        if (rest >= 0.005m) shown.Add(new SpendRow("other", string.Empty, "Other models", rest, Percent(rest, total)));
        return shown;
    }

    /// <summary>"deepseek/deepseek-v4.1-flash-1214" without the vendor, which the logo already says.</summary>
    private static string ShortModel(string providerId, string model) =>
        DeepSeekReadings.IsDeepSeek(providerId) ? model[(model.LastIndexOf('/') + 1)..] : model;

    /// <summary>
    /// The period day by day, split by provider in the order of <paramref name="providers"/> (those with cost). Always at least a
    /// week, so "today" has days to compare with.
    /// </summary>
    public static IReadOnlyList<SpendDay> SpendByDay(IReadOnlyList<DashboardProvider>? providers)
    {
        var series = (providers ?? []).Where(p => p?.Cost is { Daily.Count: > 0 })
            .Select(p => p.Cost!.Daily.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Sum(d => Math.Max(0, d.TotalCost)))).ToList();
        if (series.Count == 0) return [];
        var from = series.Min(s => s.Keys.Min());
        var to = series.Max(s => s.Keys.Max());
        return Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i))
            .Select(day => new SpendDay(day, series.Select(s => s.GetValueOrDefault(day)).ToArray())).ToList();
    }

    /// <summary>
    /// The period's use at list prices against what the plans cost for the same days. Null until every account that reports cost
    /// has a price: a total that leaves one out would flatter the rest. Every account's price counts towards what is paid, also without
    /// local logs (an additional account), and a price of 0 is a price. The price of an account first used inside the period counts from then.
    /// </summary>
    public static PlanValue? Value(IReadOnlyList<DashboardProvider>? providers, IReadOnlyDictionary<string, decimal>? planPrices, DateOnly today)
    {
        var all = (providers ?? []).Where(p => p != null).ToList();
        var costs = all.Where(p => p.Cost != null).ToList();
        if (costs.Count == 0 || costs.Any(p => Price(planPrices, p.Id) == null)) return null;
        var monthly = all.Sum(p => Price(planPrices, p.Id) ?? 0);
        var days = costs.Where(p => p.Cost!.RangeFirstUse == null).Select(p => CoveredDays(p.Cost!, today)).DefaultIfEmpty(costs.Max(p => CoveredDays(p.Cost!, today))).Max();
        var paid = all.Sum(p => (Price(planPrices, p.Id) ?? 0) * (p.Cost is { RangeFirstUse: not null } cost ? CoveredDays(cost, today) : days));
        return Multiple(costs.Sum(p => p.Cost!.RangeCost), paid) is { } multiple ? new PlanValue(monthly, multiple) : null;
    }

    /// <summary>The days the period's cost really covers: fewer than asked for when the data or the use starts inside it.</summary>
    public static int CoveredDays(DashboardCost cost, DateOnly today) => (cost.RangeCoveredFrom ?? cost.RangeFirstUse) is { } from
        ? Math.Clamp(today.DayNumber - from.DayNumber + 1, 1, Math.Max(1, cost.RangeDays)) : Math.Max(1, cost.RangeDays);

    /// <summary>"5.9x plan price", or "12x" from ten up.</summary>
    public static string MultipleText(double multiple) =>
        (multiple >= 10 ? multiple.ToString("#,0", Invariant) : multiple.ToString("0.0", Invariant)) + "x";

    private static decimal? Price(IReadOnlyDictionary<string, decimal>? prices, string id) =>
        prices != null && prices.TryGetValue(id, out var price) && price >= 0 ? price : null;

    /// <summary>
    /// <paramref name="monthlyDays"/>: the month's price times the days. That price is spread over 30 days, so the last 30 days compare with exactly
    /// one month.
    /// </summary>
    private static double? Multiple(decimal cost, decimal monthlyDays) => monthlyDays > 0 ? (double)(cost / (monthlyDays / 30m)) : null;

    private static double Percent(decimal part, decimal total) => (double)(part / total) * 100;

    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>"Today", "Last 7 days", "Last 30 days", "Last 90 days".</summary>
    public static string RangeLabel(int days) => days <= 1 ? "Today" : $"Last {days} days";

    /// <summary>The short form for selectors: "Today", "7 days", "30 days", "90 days".</summary>
    public static string RangeShortLabel(int days) => days <= 1 ? "Today" : $"{days} days";

    /// <summary>The change from <paramref name="previous"/> to <paramref name="current"/> in percent; null when there is nothing to compare with.</summary>
    public static double? ChangePercent(decimal current, decimal? previous) =>
        previous is > 0 ? (double)((current - previous.Value) / previous.Value) * 100 : null;

    /// <summary>
    /// 1 up, -1 down, 0 about the same, null with nothing to compare. Today is only part-way through, so a change smaller than one day's
    /// part of the period is no change, and today itself is never called up or down.
    /// </summary>
    public static int? TrendDirection(decimal current, decimal? previous, int days) =>
        days <= 1 || ChangePercent(current, previous) is not { } change ? null
            : Math.Abs(change) < Math.Max(5, 100.0 / days) ? 0 : Math.Sign(change);

    /// <summary>
    /// The change, for beside an arrow: "23% vs prior 7 days", "12x prior 7 days", "Same as prior 7 days"; empty when there is nothing to
    /// compare or for today.
    /// </summary>
    public static string TrendShort(decimal current, decimal? previous, int days)
    {
        var change = TrendChange(current, previous, days);
        if (change.Length == 0) return string.Empty;
        var link = TrendDirection(current, previous, days) == 0 ? " as" : change.EndsWith('x') ? string.Empty : " vs";
        return $"{change}{link} prior {days} days";
    }

    /// <summary>The change alone, for under a "vs prior" heading: "23%", "12x", "Same"; empty when there is nothing to compare or for today.</summary>
    public static string TrendChange(decimal current, decimal? previous, int days) =>
        ChangePercent(current, previous) is not { } change || TrendDirection(current, previous, days) is not { } direction ? string.Empty
            : direction == 0 ? "Same" : change >= 900 ? $"{1 + change / 100:0}x" : $"{Math.Abs(change):0}%";

    /// <summary>
    /// "Up 23% on the previous 7 days", "About the same as the previous 30 days", "12x the previous 7 days", for today
    /// "$112.30 yesterday" (a whole day against part of one is no trend), or null when the period before is unknown or had no spend.
    /// </summary>
    public static string? TrendText(decimal current, decimal? previous, int days, string currency = "USD")
    {
        if (ChangePercent(current, previous) is not { } change) return null;
        if (days <= 1) return $"{CostFormatter.Money(previous!.Value, currency)} yesterday";
        var before = $"the previous {days} days";
        if (TrendDirection(current, previous, days) == 0) return $"About the same as {before}";
        // From ten times up a percentage stops being readable
        if (change >= 900) return $"{1 + change / 100:0}x {before}";
        return change > 0 ? $"Up {change:0}% on {before}" : $"Down {-change:0}% on {before}";
    }
}
