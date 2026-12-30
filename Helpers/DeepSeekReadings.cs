using System.Globalization;
using AgentsWinBar.Models;
using AgentsWinBar.Services;

namespace AgentsWinBar.Helpers;

/// <summary>
/// The DeepSeek routes as account readings ("DeepSeek · Vercel"), so every screen draws them with the parts it has for the other accounts.
/// Provider allowances take precedence over local estimates and counts.
/// </summary>
public static class DeepSeekReadings
{
    /// <summary>The logo and name. Not a provider the app signs in to or refreshes (<see cref="ProviderConstants"/>).</summary>
    public const string Id = "deepseek";
    /// <summary><see cref="UsageWindow.HistorySource"/> of the figures from the records on this PC. The provider's own have none.</summary>
    private const string Local = "local";
    private const string MonthKey = "monthly";
    private const int FiveHours = 300, TwoHours = 120, Week = 7 * 1440;

    public static string RouteName(DeepSeekRoute route) => route switch
    {
        DeepSeekRoute.TokenHarbor => "Token Harbor",
        DeepSeekRoute.OpenCode => "OpenCode",
        DeepSeekRoute.Dlnew => "dl.new",
        DeepSeekRoute.Vercel => "Vercel",
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private static readonly string[] Keys = Enum.GetValues<DeepSeekRoute>().Select(r => $"{Id}:{r.ToString().ToLowerInvariant()}").ToArray();

    public static string Key(DeepSeekRoute route) => Keys[(int)route];

    /// <summary>Exactly the key of a route, unlike <see cref="IsDeepSeek"/>: for keys that come from a file.</summary>
    public static bool IsRoute(string? key) => RouteKey(key) != null;

    /// <summary>The key as <see cref="Key"/> writes it; null when it is not a route's.</summary>
    public static string? RouteKey(string? key) =>
        key?.StartsWith(Id, StringComparison.OrdinalIgnoreCase) == true ? Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)) : null;

    public static bool IsDeepSeek(string? key) => key != null && DashboardLayoutPlanner.BaseProvider(key) == Id;

    /// <summary>A route with one window, once it is read: the strip and the overlay leave the second bar out.</summary>
    public static bool HasOneBar(UsageData data, WidgetBar? second) => second == null && !data.IsLoading && IsDeepSeek(data.Provider);

    /// <summary>
    /// One reading per route of <paramref name="routes"/>, as of <paramref name="now"/>. Loading before the first <paramref name="usage"/>;
    /// none when no route has any use or limit on record, as on a PC that never used one.
    /// </summary>
    public static IReadOnlyList<UsageData> For(DeepSeekUsage? usage, IReadOnlyList<DeepSeekRoute> routes, DateTimeOffset now)
    {
        if (usage != null && !usage.Routes.Any(r => r.LastLimit != null || r.Windows.Any(w => w.Reported != null || w.Measured is { Requests: > 0 }))) return [];
        return routes.Select(route =>
        {
            var meter = usage?.Routes.FirstOrDefault(r => r.Route == route);
            var windows = meter == null ? [] : meter.Windows.Select(w => (w.Kind, Window: Window(meter, w, now), Blocked: IsBlocked(meter, w, now))).Where(w => w.Window != null).ToList();
            UsageWindow? Of(params DeepSeekWindowKind[] kinds) => windows.FirstOrDefault(w => kinds.Contains(w.Kind)).Window;
            return new UsageData
            {
                Provider = Key(route),
                AccountLabel = RouteName(route),
                // Two of the same logo need telling apart in the strip and the overlay
                AccountMark = routes.Count > 1 ? RouteName(route)[..1].ToUpperInvariant() : string.Empty,
                Plan = route == DeepSeekRoute.Vercel ? "Token Pass" : "Free",
                Status = meter?.ApiReadUtc == null ? "records on this PC" : "remote",
                // At a recorded limit the use is known
                IsEstimate = meter?.ApiReadUtc == null && windows.Any(w => !w.Blocked && w.Window is { NoMeter: false }),
                IsLoading = usage == null,
                FetchedAt = (meter?.ApiReadUtc ?? usage?.AsOfUtc ?? now).UtcDateTime,
                UsageFetchOutcome = windows.Count > 0 ? FetchOutcome.Success : FetchOutcome.Unavailable,
                Session = Of(DeepSeekWindowKind.FiveHours, DeepSeekWindowKind.RecentTwoHours),
                Weekly = Of(DeepSeekWindowKind.UtcWeek, DeepSeekWindowKind.SevenDays),
                ExtraWindows = Of(DeepSeekWindowKind.BillingMonth) is { } month
                    ? [new ExtraUsageWindow { Key = MonthKey, Title = WindowTitles.Monthly, Window = month }] : []
            };
        }).ToList();
    }

    /// <summary>
    /// The cost of a route as of <paramref name="today"/>, in the form of the other providers' log scans. Null for a route without a known price
    /// and for one never used.
    /// </summary>
    public static CostData? Cost(DeepSeekMeter route, DateOnly today)
    {
        if (route.Spend is not { } spend) return null;
        var read = spend.ReadUtc.UtcDateTime;
        var last30 = spend.Days.Where(d => d.Date > today.AddDays(-30) && d.Date <= today).ToArray();
        var now = last30.FirstOrDefault(d => d.Date == today);
        return new CostData
        {
            Provider = Key(route.Route), TodayCostUSD = now?.TotalCost ?? 0, TodayTokens = now?.TotalTokens ?? 0,
            Last30DaysCostUSD = last30.Sum(d => d.TotalCost), Last30DaysTokens = last30.Sum(d => d.TotalTokens),
            Provenance = "native-jsonl", Coverage = new() { Priced = spend.Requests }, Daily = spend.Days, FirstSession = spend.FirstSession,
            FetchedAt = read, LastSuccessfulFetch = read, FetchOutcome = FetchOutcome.Success,
            IsStale = spend.IsStale, StaleReason = spend.IsStale ? "The records on this PC could not be read." : null
        };
    }

    /// <summary>What the charts of the estimates have missed: how each grew since its last sample in <paramref name="history"/>, from the records. Oldest
    /// first within a window. The provider's own figures cannot be told for a time that has passed.</summary>
    public static IEnumerable<UsageHistorySample> Course(DeepSeekUsage usage, UsageHistoryStore history) =>
        from route in usage.Routes
        from window in route.Windows
        where window.Course != null
        let provider = Key(route.Route)
        let key = UsageHistoryStore.SourceKey(window.Kind switch
        {
            DeepSeekWindowKind.FiveHours or DeepSeekWindowKind.RecentTwoHours => "session",
            DeepSeekWindowKind.BillingMonth => UsageHistoryStore.ExtraWindowKey(new() { Key = MonthKey }),
            _ => "weekly"
        }, Local)
        from point in window.Course!(history.LastTimestamp(provider, key))
        select new UsageHistorySample
        {
            Timestamp = point.At.UtcDateTime,
            Provider = provider,
            WindowKey = key,
            UsedPercent = Math.Min(100, (double)point.Percent),
            ResetsAt = point.ResetUtc.UtcDateTime
        };

    /// <summary>Null when nothing is known of the window: its records could not be read and no block is active.</summary>
    private static UsageWindow? Window(DeepSeekMeter route, DeepSeekWindow window, DateTimeOffset now)
    {
        var blocked = IsBlocked(route, window, now);
        // The reading is older than the clock: a window that ended since starts empty
        var ended = window.ResetUtc <= now;
        if (window.Reported != null && (ended || window.Reported.Percent == null)) return null;
        if (window.Reported == null && window.Measured == null && !blocked) return null;
        var metered = window.Reported != null || window.Kind is DeepSeekWindowKind.UtcWeek or DeepSeekWindowKind.FiveHours or DeepSeekWindowKind.BillingMonth;
        var more = route.UsageState == DeepSeekSourceState.Partial;
        var reset = blocked && window.Reported == null ? route.BlockedUntilUtc : ended ? null : window.ResetUtc;
        return new UsageWindow
        {
            NoMeter = !metered,
            HistorySource = window.Reported == null ? Local : string.Empty,
            ReportedPercent = window.Reported?.Percent is { } percent ? (double)percent :
                blocked ? 100 : ended || window.Estimate == null ? 0 : Math.Min(100, (double)window.Estimate.Percent),
            ResetAt = reset?.UtcDateTime,
            WindowMinutes = window.Kind switch
            {
                DeepSeekWindowKind.FiveHours => FiveHours,
                DeepSeekWindowKind.RecentTwoHours => TwoHours,
                DeepSeekWindowKind.BillingMonth => window is { StartUtc: { } start, ResetUtc: { } end } ? (int)(end - start).TotalMinutes : 0,
                _ => Week
            },
            Counted = window.Measured is { } counts && !ended ? new CountedUse(counts.Requests, counts.TotalTokens, more) : null,
            Detail = string.Join('\n', Details().Where(l => l != null))
        };

        IEnumerable<string?> Details()
        {
            if (!ended && window.Estimate is { } estimate)
                yield return $"Estimated: {(more ? "at least " : string.Empty)}{Amounts(estimate)}";
            if (!ended && window.Measured is { } counts)
                yield return $"Counted on this PC: {new CountedUse(counts.Requests, counts.TotalTokens, more).Text}";
            if (reset != null && (blocked && window.Reported == null ? route.LastLimit?.UntilEstimated == true : window.TimingEstimated)) yield return "Reset time: estimated";
        }
    }

    /// <summary>
    /// The window a recorded block belongs to. The record does not name it, so with several it is told from the block's length: longer than the
    /// 5-hour window can last, it is the month.
    /// </summary>
    private static bool IsBlocked(DeepSeekMeter route, DeepSeekWindow window, DateTimeOffset now) =>
        window.Reported != null ? window.Reported.Exhausted == true && window.ResetUtc > now :
        route.BlockedUntilUtc is { } until && until > now &&
        (route.Windows.Count == 1 || window.Kind == (until - (route.LastLimit?.HitUtc ?? now) <= TimeSpan.FromHours(5)
            ? DeepSeekWindowKind.FiveHours : DeepSeekWindowKind.BillingMonth));

    private static string Amounts(DeepSeekEstimate estimate) => estimate.Unit == DeepSeekUnit.Usd
        ? $"{CostFormatter.Money(estimate.Used)} of ${estimate.Allowance.ToString("#,0.##", CultureInfo.InvariantCulture)} at list prices"
        : $"{CostFormatter.Tokens((long)estimate.Used)} of {CostFormatter.Tokens((long)estimate.Allowance)} counted tokens";
}
