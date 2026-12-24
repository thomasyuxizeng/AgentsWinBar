namespace AgentsWinBar.Helpers;

/// <summary>Quiet caption for last-known-good data: empty when fresh, "Stale · last updated 12m ago" otherwise.</summary>
public static class StaleCaption
{
    /// <summary>"just now", "12m ago", "3h ago", "2d ago".</summary>
    public static string Age(DateTime utc, DateTime nowUtc)
    {
        var span = nowUtc - DashboardValues.Utc(utc);
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalMinutes < 1 ? "just now"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes}m ago"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours}h ago"
            : $"{(int)span.TotalDays}d ago";
    }

    /// <summary>The short form beside a warning mark: "19h old", or "Old" when the time is not known.</summary>
    public static string Old(DateTime? utc, DateTime nowUtc) => utc is not { } at ? "Old" : Age(at, nowUtc) switch
    {
        "just now" => "<1m old",
        var age => age.Replace(" ago", " old")
    };

    /// <summary>Empty when <paramref name="isStale"/> is false, so fresh data shows no extra text.</summary>
    public static string Text(bool isStale, DateTime? lastSuccessUtc, DateTime nowUtc) =>
        !isStale ? string.Empty
        : lastSuccessUtc is { } at ? $"Stale · last updated {Age(at, nowUtc)}"
        : "Stale · last update unknown";

    /// <summary>The same for cost totals, where usage can have a stale line of its own: "Costs last updated 7h ago".</summary>
    public static string CostText(bool isStale, DateTime? lastSuccessUtc, DateTime nowUtc) =>
        !isStale ? string.Empty
        : lastSuccessUtc is { } at ? $"Costs last updated {Age(at, nowUtc)}"
        : "Costs may be out of date";

    /// <summary>The flyout's footer: "Updated 12m ago", or that there has been no refresh yet (<paramref name="lastRefresh"/> unset).</summary>
    public static string Footer(DateTime lastRefresh, DateTime nowUtc) =>
        lastRefresh == default ? "Not updated yet" : $"Updated {Age(lastRefresh, nowUtc)}";

    /// <summary>
    /// The header's freshness line for a signed-out provider: its numbers are the last ones read before the sign-out.
    /// The banner says why, so this only says how old they are ("Last numbers from 3h ago").
    /// </summary>
    public static string SignedOutText(bool hasNumbers, DateTime? lastSuccessUtc, DateTime nowUtc) =>
        !hasNumbers ? "No usage numbers"
        : lastSuccessUtc is { } at ? $"Last numbers from {Age(at, nowUtc)}"
        : "Last numbers are out of date";

    /// <summary>Status-specific caption; empty when fresh. "Stale · status last checked 12m ago".</summary>
    public static string StatusText(bool isStale, DateTime? lastSuccessUtc, DateTime nowUtc) =>
        !isStale ? string.Empty
        : lastSuccessUtc is { } at ? $"Stale · status last checked {Age(at, nowUtc)}"
        : "Stale · status last check unknown";

    /// <summary>The status caption when stale, otherwise <paramref name="fresh"/> unchanged.</summary>
    public static string StatusLine(bool isStale, DateTime? lastSuccessUtc, DateTime nowUtc, string fresh) =>
        isStale ? StatusText(true, lastSuccessUtc, nowUtc) : fresh;
}
