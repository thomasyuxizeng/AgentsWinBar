using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// The DeepSeek routes run through Claude Code, so Claude's log scan counts their tokens as well (and a cost, with a price for the model in
/// custom-pricing.json). Where a route has a cost of its own, its requests are taken out of Claude's figures. Only what the route counted goes:
/// the rest of the model, such as use through a route without a price, stays with Claude.
/// </summary>
internal static class SpendOverlap
{
    /// <summary>Claude's <paramref name="cost"/> without the days in <paramref name="counted"/>.</summary>
    internal static CostData Without(CostData cost, ILookup<DateOnly, DailyCost> counted, DateOnly today)
    {
        if (counted.Count == 0) return cost;
        decimal todayCost = 0, last30Cost = 0;
        long todayTokens = 0, last30Tokens = 0;
        var daily = cost.Daily.Select(day =>
        {
            var left = Without(day, counted);
            var (removedCost, removedTokens) = (day.TotalCost - left.TotalCost, day.TotalTokens - left.TotalTokens);
            if (day.Date == today) (todayCost, todayTokens) = (todayCost + removedCost, todayTokens + removedTokens);
            if (day.Date > today.AddDays(-30) && day.Date <= today) (last30Cost, last30Tokens) = (last30Cost + removedCost, last30Tokens + removedTokens);
            return left;
        }).ToArray();
        return cost with
        {
            Daily = daily, TodayCostUSD = Math.Max(0, cost.TodayCostUSD - todayCost), TodayTokens = Math.Max(0, cost.TodayTokens - todayTokens),
            Last30DaysCostUSD = Math.Max(0, cost.Last30DaysCostUSD - last30Cost), Last30DaysTokens = Math.Max(0, cost.Last30DaysTokens - last30Tokens)
        };
    }

    /// <summary>A day without what <paramref name="counted"/> has of the same model on that day. A counted day has one model.</summary>
    internal static DailyCost Without(DailyCost day, ILookup<DateOnly, DailyCost> counted)
    {
        foreach (var other in counted[day.Date])
        {
            var name = other.ModelBreakdowns.FirstOrDefault()?.ModelName;
            var model = day.ModelBreakdowns.FirstOrDefault(m => string.Equals(m.ModelName, name, StringComparison.OrdinalIgnoreCase));
            // The two scans are not of the same moment, so Claude's can have less
            var tokens = Math.Min(model?.TotalTokens ?? 0, other.TotalTokens);
            if (model == null || tokens <= 0) continue;
            var cost = (model.Cost ?? 0) * tokens / model.TotalTokens;
            long Less(long all, long part) => Math.Max(0, all - (long)((decimal)part * tokens / other.TotalTokens));
            day = day with
            {
                TotalCost = Math.Max(0, day.TotalCost - cost), TotalTokens = Math.Max(0, day.TotalTokens - tokens),
                InputTokens = Less(day.InputTokens, other.InputTokens), OutputTokens = Less(day.OutputTokens, other.OutputTokens),
                CacheReadTokens = Less(day.CacheReadTokens, other.CacheReadTokens), CacheCreationTokens = Less(day.CacheCreationTokens, other.CacheCreationTokens),
                UnpricedTokens = model.Cost == null ? Math.Max(0, day.UnpricedTokens - tokens) : day.UnpricedTokens,
                ModelBreakdowns = day.ModelBreakdowns.Where(m => m != model).Concat(tokens == model.TotalTokens ? []
                    : [model with { TotalTokens = model.TotalTokens - tokens, Cost = model.Cost - cost }]).ToArray()
            };
        }
        return day;
    }
}
