using System.Globalization;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// One row of the dashboard's DeepSeek card: a route's use in one window as short values. Requests and tokens are counted from local records;
/// anything worked out instead has <see cref="About"/> before it. A value nobody knows is <see cref="WindowLine.NoValue"/>, never zero.
/// <see cref="Tip"/> has the same facts in full, one a line.
/// </summary>
public sealed record DeepSeekLine
{
    /// <summary>Before every estimated figure or time.</summary>
    public const string About = "~";

    public string Name { get; init; } = string.Empty;
    /// <summary>"Free" or "Token Pass".</summary>
    public string Plan { get; init; } = string.Empty;
    /// <summary>False for a route's further windows, which leave the name and the block to its first row.</summary>
    public bool IsFirst { get; init; }
    public string Window { get; init; } = string.Empty;

    /// <summary>"~20%", "At limit" while a recorded block is active.</summary>
    public string Used { get; init; } = WindowLine.NoValue;
    /// <summary>What the bar fills; -1 without a bar, when the size of the allowance is not known.</summary>
    public double UsedPercent { get; init; } = -1;
    /// <summary>How much of the window's time has passed; -1 when unknown.</summary>
    public double TimePercent { get; init; } = -1;
    /// <summary>"~$1.96 of $10".</summary>
    public string Allowance { get; init; } = WindowLine.NoValue;
    public string Requests { get; init; } = WindowLine.NoValue;
    public string Tokens { get; init; } = WindowLine.NoValue;
    public string Reset { get; init; } = WindowLine.NoValue;
    /// <summary>"Wed 30 Dec, 4:19 AM"; "Unknown" when the records of blocks could not be read.</summary>
    public string BlockedUntil { get; init; } = string.Empty;
    public bool IsBlocked { get; init; }
    public string Tip { get; init; } = string.Empty;

    /// <summary>The card's rows in route order; none when no route has any use or limit on record, so the card stays away.</summary>
    public static IReadOnlyList<DeepSeekLine> For(DeepSeekUsage? usage, DateTimeOffset now, TimeZoneInfo zone) =>
        usage == null || !usage.Routes.Any(r => r.LastLimit != null || r.Windows.Any(w => w.Measured is { Requests: > 0 })) ? []
            : usage.Routes.SelectMany(route => route.Windows.Select((window, i) => Build(route, window, i == 0, now, zone))).ToList();

    private static DeepSeekLine Build(DeepSeekMeter route, DeepSeekWindow window, bool first, DateTimeOffset now, TimeZoneInfo zone)
    {
        // The snapshot is older than the clock: a block or a window can have ended since it was read
        var blockedUntil = route.BlockedUntilUtc > now ? route.BlockedUntilUtc : null;
        var ended = window.ResetUtc <= now;
        var measured = ended ? null : window.Measured;
        var estimate = ended ? null : window.Estimate;
        // Which of several windows a block belongs to is not recorded, so then it only shows as the route's block
        var atLimit = blockedUntil != null && route.Windows.Count == 1;
        // Records that could not all be read: at least this much
        var more = route.UsageState == DeepSeekSourceState.Partial ? "+" : string.Empty;

        var (name, plan) = Names(route.Route);
        var used = estimate == null ? null : estimate.Percent is > 0 and < 1 ? "<1%" : $"{About}{Math.Floor(estimate.Percent):0}%{more}";
        var allowance = estimate == null ? null : Amounts(estimate, more);
        var reset = window.ResetUtc is { } at && !ended
            ? (window.TimingEstimated ? About : string.Empty) + PaceCalculator.FormatShort((at - now).TotalMinutes) : WindowLine.NoValue;
        var blocked = blockedUntil is { } until ? (route.LastLimit!.UntilEstimated ? About : string.Empty) + WindowLine.When(until.UtcDateTime, zone) : null;

        return new DeepSeekLine
        {
            Name = name, Plan = plan, IsFirst = first, Window = WindowName(window),
            Used = atLimit ? "At limit" : used ?? WindowLine.NoValue,
            UsedPercent = atLimit ? 100 : estimate != null ? Math.Round((double)estimate.Percent, 1) : -1,
            TimePercent = !ended && window is { StartUtc: { } start, ResetUtc: { } end } && end > start
                ? Math.Round(Math.Clamp((now - start) / (end - start) * 100, 0, 100), 1) : -1,
            Allowance = allowance ?? WindowLine.NoValue,
            Requests = measured == null ? WindowLine.NoValue : Count(measured.Requests) + more,
            Tokens = measured == null ? WindowLine.NoValue : CostFormatter.Tokens(measured.TotalTokens) + more,
            Reset = reset,
            IsBlocked = blocked != null,
            BlockedUntil = !first ? string.Empty : blocked ?? (route.LimitSourceAvailable ? WindowLine.NoValue : "Unknown"),
            Tip = string.Join('\n', TipLines().Where(l => l != null))
        };

        IEnumerable<string?> TipLines()
        {
            yield return $"{name} {plan}, {Period(window)}";
            if (blocked != null) yield return $"Blocked until: {blocked}{(route.LastLimit!.UntilEstimated ? " (estimated, no retry time was given)" : string.Empty)}";
            else if (!route.LimitSourceAvailable) yield return "Blocks: the records could not be read";
            if (route.LastLimit is { } limit) yield return $"Last limit hit: {WindowLine.When(limit.HitUtc.UtcDateTime, zone)}";
            if (used != null) yield return $"Estimated use: {used}, {allowance}{Basis(window.Kind)}";
            else if (!ended && measured != null) yield return "Allowance: size not known";
            if (measured != null)
                yield return $"Counted on this PC: {Count(measured.Requests)} requests, {CostFormatter.Tokens(measured.TotalTokens)} tokens " +
                    $"({CostFormatter.Tokens(measured.CacheRead)} cached)";
            else yield return ended ? "Reset since the last reading" : "Use: no records on this PC could be read";
            if (more.Length > 0 && measured != null) yield return "Some records could not be read, so the use is at least this much";
            if (window.ResetUtc is { } resets && !ended)
                yield return $"Resets: in {PaceCalculator.FormatDuration((resets - now).TotalMinutes)} · {WindowLine.When(resets.UtcDateTime, zone)}" +
                    (window.TimingEstimated ? " (estimated)" : string.Empty);
        }
    }

    private static (string Name, string Plan) Names(DeepSeekRoute route) => route switch
    {
        DeepSeekRoute.TokenHarbor => ("Token Harbor", "Free"),
        DeepSeekRoute.OpenCode => ("OpenCode", "Free"),
        DeepSeekRoute.Dlnew => ("dl.new", "Free"),
        DeepSeekRoute.Vercel => ("Vercel", "Token Pass"),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private static string WindowName(DeepSeekWindow window) => window.Kind switch
    {
        // Without a reported reset the seven days are only the last ones, not the account's own
        DeepSeekWindowKind.SevenDays => window.TimingEstimated ? "Last 7d" : "7 days",
        DeepSeekWindowKind.RecentTwoHours => "Last 2h",
        DeepSeekWindowKind.UtcWeek => "Week",
        DeepSeekWindowKind.FiveHours => "5 hours",
        _ => "Month"
    };

    private static string Period(DeepSeekWindow window) => window.Kind switch
    {
        DeepSeekWindowKind.SevenDays => window.TimingEstimated ? "the last 7 days at most" : "7-day window",
        DeepSeekWindowKind.RecentTwoHours => "the last 2 hours",
        DeepSeekWindowKind.UtcWeek => "week from Monday, UTC",
        DeepSeekWindowKind.FiveHours => window.StartUtc == null ? "5-hour window, not started" : "5-hour window",
        _ => "month from the 28th, UTC"
    };

    private static string Basis(DeepSeekWindowKind kind) => kind switch
    {
        DeepSeekWindowKind.UtcWeek => " tokens (cached input counts 2%)",
        DeepSeekWindowKind.FiveHours or DeepSeekWindowKind.BillingMonth => " at list prices",
        _ => string.Empty
    };

    private static string Amounts(DeepSeekEstimate estimate, string more) => estimate.Unit == DeepSeekUnit.Usd
        ? $"{About}{CostFormatter.Money(estimate.Used)}{more} of ${estimate.Allowance.ToString("#,0.##", CultureInfo.InvariantCulture)}"
        : $"{About}{Thousands(estimate.Used)}{more} of {About}{Thousands(estimate.Allowance)}";

    // An estimate to the nearest thousand: a decimal would claim more than is known
    private static string Thousands(decimal tokens) => tokens is >= 1_000 and < 999_500
        ? $"{decimal.Round(tokens / 1000, MidpointRounding.AwayFromZero):0}K" : CostFormatter.Tokens((long)tokens);

    private static string Count(long value) => value.ToString("#,0", CultureInfo.InvariantCulture);
}
