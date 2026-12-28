namespace AgentsWinBar.Models;

public enum DeepSeekRoute { TokenHarbor, OpenCode, Dlnew, Vercel }
public enum DeepSeekSourceState { Available, Partial, Unavailable }
public enum DeepSeekWindowKind { SevenDays, RecentTwoHours, UtcWeek, FiveHours, BillingMonth }
public enum DeepSeekUnit { CountedTokens, Usd }

// Request and token counts are measured from local records. Null means no usable source.
public sealed record DeepSeekCounts(long Requests, long Input, long CacheRead, long CacheWrite,
    long Output, long Reasoning)
{
    public long TotalTokens => Input + CacheRead + CacheWrite + Output + Reasoning;
}

public sealed record DeepSeekEstimate(DeepSeekUnit Unit, decimal Used, decimal Allowance)
{
    public decimal Percent => Used * 100 / Allowance;
}

public enum DeepSeekApiState { LocalOnly, MissingKey, Unavailable, Rejected, NoPass, Live, FreeUnavailable }

// Only fields supplied by the provider or calculated directly from its quota are populated.
public sealed record DeepSeekAllowance(decimal? Percent, decimal? UsedUsd = null,
    decimal? LimitUsd = null, decimal? RemainingUsd = null, bool? Exhausted = null);

// What the estimate of a window stood at after one request.
public sealed record DeepSeekPoint(DateTimeOffset At, decimal Percent, DateTimeOffset ResetUtc);

// How the estimate grew after a time, from the start without one. Worked out when asked for, as nearly all of it is on record already.
public delegate IEnumerable<DeepSeekPoint> DeepSeekCourse(DateTimeOffset? after);

public sealed record DeepSeekWindow(DeepSeekWindowKind Kind, DateTimeOffset? StartUtc,
    DateTimeOffset? ResetUtc, bool TimingEstimated, DeepSeekCounts? Measured, DeepSeekEstimate? Estimate,
    DeepSeekAllowance? Reported = null, DeepSeekCourse? Course = null);

public sealed record DeepSeekLimit(DateTimeOffset HitUtc, DateTimeOffset? UntilUtc, bool UntilEstimated);

public sealed record DeepSeekMeter(DeepSeekRoute Route, DeepSeekSourceState UsageState,
    bool LimitSourceAvailable, DeepSeekLimit? LastLimit, DateTimeOffset? BlockedUntilUtc,
    IReadOnlyList<DeepSeekWindow> Windows, DeepSeekApiState ApiState = DeepSeekApiState.LocalOnly,
    DateTimeOffset? ApiReadUtc = null);

public sealed record DeepSeekUsage(DateTimeOffset AsOfUtc, IReadOnlyList<DeepSeekMeter> Routes);
