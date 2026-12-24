using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// One account's room left right now: the window closest to its limit decides it (an account at 95% weekly has 5% left,
/// however empty its 5-hour window is). <paramref name="PerDayToLast"/> is how much a day can be used so the rest lasts
/// until that window resets (only for windows with a day or more to go).
/// </summary>
public sealed record HeadroomEntry(string ProviderId, string Name, double LeftPercent, string WindowTitle,
    DateTime? ResetsAtUtc, PaceProjection Pace, double? PerDayToLast, bool IsStale);

/// <summary>One provider's part of the spend in the chosen period.</summary>
public sealed record SpendShare(string ProviderId, string Name, decimal Cost, double Percent);

/// <summary>
/// The dashboard's at-a-glance answers, computed only from what the snapshot already holds: which account has the most
/// room now (and how fast it can be used to last), where the period's spend went, and how it compares with the period
/// before. No WinUI types, so it is unit tested; the page only formats the results.
/// </summary>
public static class DashboardInsights
{
    /// <summary>
    /// Accounts by room left, most first. Signed-out accounts and accounts with no known percent are left out. Each
    /// account is judged by its own windows (Session, Weekly, model windows); an extra pool such as Gemini's External
    /// counts only when the account has nothing else.
    /// </summary>
    public static IReadOnlyList<HeadroomEntry> Headroom(IReadOnlyList<DashboardProvider>? providers, DateTime nowUtc)
    {
        var entries = new List<HeadroomEntry>();
        foreach (var provider in providers ?? [])
        {
            if (provider == null || provider.AuthRequired) continue;
            var known = provider.Windows.Where(w => w.UsedPercentKnown).ToList();
            var own = known.Where(w => w.Kind != DashboardWindowKind.Extra).ToList();
            var windows = own.Count > 0 ? own : known;
            if (windows.Count == 0) continue;
            // The tightest window; between equals, the one that frees up last is the real limit
            var limiting = windows.OrderByDescending(w => w.UsedPercent)
                .ThenByDescending(w => w.ResetsAtUtc ?? DateTime.MaxValue).First();
            var left = Math.Clamp(100 - limiting.UsedPercent, 0, 100);
            double? perDay = null;
            if (limiting.ResetsAtUtc is { } reset)
            {
                var days = (DashboardValues.Utc(reset) - nowUtc).TotalDays;
                if (days >= 1) perDay = left / days;
            }
            entries.Add(new HeadroomEntry(provider.Id, provider.DisplayName, left, limiting.Title, limiting.ResetsAtUtc,
                limiting.Pace, perDay, DashboardGlance.IsStale(provider) || !string.IsNullOrWhiteSpace(provider.Error)));
        }
        return entries.OrderByDescending(e => e.LeftPercent).ThenBy(e => e.ResetsAtUtc ?? DateTime.MaxValue)
            .ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>"38% left" (rounded down, so room is never overstated) or "At limit".</summary>
    public static string HeadroomLeft(HeadroomEntry entry) =>
        entry.LeftPercent < 1 ? "At limit" : $"{Math.Floor(entry.LeftPercent):0}% left";

    /// <summary>
    /// The line under an account's room: which window limits it, when that window resets, and either when the current
    /// pace runs it out or how much a day can be used for it to last ("Weekly · resets in 2d 4h · about 14% a day to last").
    /// </summary>
    public static string HeadroomDetail(HeadroomEntry entry, DateTime nowUtc)
    {
        var parts = new List<string> { string.IsNullOrWhiteSpace(entry.WindowTitle) ? "Usage" : entry.WindowTitle };
        var atLimit = entry.LeftPercent < 1;
        if (!atLimit && entry.Pace.Kind == PaceKind.WillRunOut)
            parts.Add($"runs out in {PaceCalculator.FormatDuration(entry.Pace.MinutesToLimit)} at this pace");
        if (entry.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) > nowUtc)
            parts.Add($"resets in {PaceCalculator.FormatDuration((DashboardValues.Utc(reset) - nowUtc).TotalMinutes)}");
        if (!atLimit && entry.Pace.Kind != PaceKind.WillRunOut && entry.PerDayToLast is { } perDay)
            parts.Add($"about {Math.Floor(perDay):0}% a day to last");
        if (entry.IsStale) parts.Add("last known reading");
        return string.Join(" · ", parts);
    }

    /// <summary>Each provider's share of the period's estimated spend, largest first; empty when nothing was spent.</summary>
    public static IReadOnlyList<SpendShare> SpendShares(IReadOnlyList<DashboardProvider>? providers)
    {
        var costs = (providers ?? []).Where(p => p?.Cost is { RangeCost: > 0 }).ToList();
        var total = costs.Sum(p => p.Cost!.RangeCost);
        if (total <= 0) return [];
        return costs.Select(p => new SpendShare(p.Id, p.DisplayName, p.Cost!.RangeCost, (double)(p.Cost.RangeCost / total) * 100))
            .OrderByDescending(s => s.Cost).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>"Today", "Last 7 days", "Last 30 days", "Last 90 days".</summary>
    public static string RangeLabel(int days) => days <= 1 ? "Today" : $"Last {days} days";

    /// <summary>The short form for selectors: "Today", "7 days", "30 days", "90 days".</summary>
    public static string RangeShortLabel(int days) => days <= 1 ? "Today" : $"{days} days";

    /// <summary>The period before the range, as a sentence ends: "yesterday", "the previous 7 days".</summary>
    public static string PreviousLabel(int days) => days <= 1 ? "yesterday" : $"the previous {days} days";

    /// <summary>The change from <paramref name="previous"/> to <paramref name="current"/> in percent; null when there is nothing to compare with.</summary>
    public static double? ChangePercent(decimal current, decimal? previous) =>
        previous is > 0 ? (double)((current - previous.Value) / previous.Value) * 100 : null;

    /// <summary>
    /// "Up 23% on the previous 7 days", "Down 8% on yesterday", "About the same as the previous 30 days" (within 5%),
    /// "12x yesterday", or null when the period before is unknown or had no spend.
    /// </summary>
    public static string? TrendText(decimal current, decimal? previous, int days)
    {
        if (ChangePercent(current, previous) is not { } change) return null;
        var before = PreviousLabel(days);
        if (Math.Abs(change) < 5) return $"About the same as {before}";
        // From ten times up a percentage stops being readable
        if (change >= 900) return $"{1 + change / 100:0}x {before}";
        return change > 0 ? $"Up {change:0}% on {before}" : $"Down {-change:0}% on {before}";
    }
}
