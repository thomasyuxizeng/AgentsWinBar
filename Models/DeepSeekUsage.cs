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

public sealed record DeepSeekWindow(DeepSeekWindowKind Kind, DateTimeOffset? StartUtc,
    DateTimeOffset? ResetUtc, bool TimingEstimated, DeepSeekCounts? Measured, DeepSeekEstimate? Estimate);

public sealed record DeepSeekLimit(DateTimeOffset HitUtc, DateTimeOffset? UntilUtc, bool UntilEstimated);

public sealed record DeepSeekMeter(DeepSeekRoute Route, DeepSeekSourceState UsageState,
    bool LimitSourceAvailable, DeepSeekLimit? LastLimit, DateTimeOffset? BlockedUntilUtc,
    IReadOnlyList<DeepSeekWindow> Windows);

public sealed record DeepSeekUsage(DateTimeOffset AsOfUtc, IReadOnlyList<DeepSeekMeter> Routes)
{
    public DeepSeekUsage Only(IReadOnlyCollection<DeepSeekRoute> routes) => this with { Routes = Routes.Where(r => routes.Contains(r.Route)).ToList() };
}
