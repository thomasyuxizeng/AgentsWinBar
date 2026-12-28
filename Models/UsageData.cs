namespace AgentsWinBar.Models;

/// <summary>Fetch validity is independent of numeric values: a successful zero is a real reading.</summary>
public enum FetchOutcome { Unknown, Success, Unavailable, Failed }

/// <summary>
/// Represents usage data for a provider.
/// </summary>
public record UsageData
{
    public string Provider { get; init; } = string.Empty;
    public string? Plan { get; init; }
    public UsageWindow? Session { get; init; }
    public UsageWindow? Weekly { get; init; }
    public UsageWindow? Tertiary { get; init; }

    /// <summary>
    /// Additional titled windows shown only on the detail page (e.g. Antigravity's Claude and GPT quota).
    /// </summary>
    public IReadOnlyList<ExtraUsageWindow> ExtraWindows { get; init; } = [];

    public CreditsInfo? Credits { get; init; }
    /// <summary>Limit resets saved up; null when the provider does not say.</summary>
    public BankedResets? BankedResets { get; init; }
    /// <summary>A monthly limit on money or credits beside the windows; null when there is none or the provider does not say.</summary>
    public SpendLimit? SpendLimit { get; init; }
    public DateTime FetchedAt { get; init; } = DateTime.UtcNow;
    /// <summary>When the provider's numbers were read (the CLI's usage.updatedAt, UTC). Can be much older than
    /// <see cref="FetchedAt"/> when the shim serves a cached result.</summary>
    public DateTime? DataUpdatedAt { get; init; }
    /// <summary>The shim served an existing observation rather than fetching a new one.</summary>
    public bool UsageIsCached { get; init; }
    public DateTime? CacheUpdatedAt { get; init; }
    public FetchOutcome UsageFetchOutcome { get; init; }
    public FetchOutcome StatusFetchOutcome { get; init; }
    public bool UsageIsStale { get; init; }
    public bool StatusIsStale { get; init; }
    public DateTime? LastSuccessfulFetch { get; init; }
    public DateTime? LastSuccessfulStatusFetch { get; init; }
    public bool HasUsage => Session != null || Weekly != null || Tertiary != null || ExtraWindows?.Count > 0 || Credits != null;
    public bool IsStale => UsageIsStale || StatusIsStale || Cost?.IsStale == true || DateTime.UtcNow - Helpers.DashboardValues.Utc(FetchedAt) > TimeSpan.FromMinutes(5);
    public string? Status { get; init; }
    public ProviderStatus? ServiceStatus { get; init; }
    public CostData? Cost { get; init; }
    public string? Error { get; init; }
    /// <summary>Session-only sign-out state, recomputed on refresh and never restored from disk.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AuthRequired { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AuthMessage { get; init; }
    /// <summary>Session-only: the stored sign-in has expired and the provider's own tool is expected to renew it.
    /// Not a sign-out: the app keeps the last reading and never asks the user to sign in for it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SignInExpired { get; init; }
    /// <summary>Session-only: the reading was restored from the cache at start-up and the first refresh has not answered yet.
    /// It is marked <see cref="UsageIsStale"/> for the dashboard, but the card and the strip do not call it old for that
    /// moment. The refresh's own result replaces the whole item, so this never outlives the first refresh.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsageAwaitsFirstRefresh { get; init; }
    /// <summary>Session-only: the read began and ended inside one unchanged 429 cooldown, so the native reader answered
    /// from its hold without calling the usage endpoint. Set on the result of a read only, never cached or saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsageAnsweredFromHold { get; init; }
    /// <summary>Session-only: the user's label for an additional account (null for the main account). Set by the view
    /// model on readings whose <see cref="Provider"/> is an account key such as <c>gemini:&lt;id&gt;</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AccountLabel { get; init; }
    /// <summary>Session-only: the short mark on an additional account's logo in the strip and the overlay ("W" for "Work"); empty for the main account.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AccountMark { get; init; } = string.Empty;
    /// <summary>Session-only: the percentages are worked out from local records, not reported by the provider.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEstimate { get; init; }
    /// <summary>Indicates the final provider command failed with shell exit code 127.</summary>
    public bool CommandNotFound { get; init; }
    public bool IsLoading { get; init; }

    public bool HasWeekly => Weekly != null;
    public bool HasTertiary => Tertiary != null;
    public bool HasExtraWindows => ExtraWindows.Count > 0;
    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>The session window's name: "5-hour", or its real length when a provider reports another ("3-hour", "Weekly", "30-day").</summary>
    public string SessionLabel => Session?.WindowMinutes switch
    {
        10080 => Helpers.WindowTitles.Weekly,
        >= 60 and < 1440 and var minutes when minutes % 60 == 0 => $"{minutes / 60}-hour",
        >= 1440 and var minutes when minutes % 1440 == 0 => $"{minutes / 1440}-day",
        _ => Helpers.WindowTitles.FiveHour
    };

    /// <summary>
    /// Gets the display label for the weekly usage ("Weekly" for all providers).
    /// </summary>
    public string WeeklyLabel => Helpers.WindowTitles.Weekly;

    /// <summary>The provider id, also for an additional account's reading (its key "gemini:&lt;id&gt;" is "gemini").</summary>
    private string BaseProvider => AccountKey.IsAdditional(Provider) ? AccountKey.Provider(Provider) : Provider.ToLowerInvariant();

    /// <summary>
    /// Gets the display label for the tertiary usage (e.g., "Sonnet weekly" for Claude).
    /// </summary>
    public string TertiaryLabel => BaseProvider switch
    {
        "claude" => "Sonnet weekly",
        _ => "Additional"
    };
}

/// <summary>Health reported by the provider's status page, independent of CLI fetch errors.</summary>
public record ProviderStatus
{
    public ProviderStatusIndicator Indicator { get; init; }
    public string? Description { get; init; }
    public string? Url { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public string? IncidentTitle { get; init; }
    public string? LatestUpdateText { get; init; }
    public DateTime? LatestUpdateAt { get; init; }
}

public enum ProviderStatusIndicator
{
    Unknown,
    None,
    Minor,
    Major,
    Critical,
    Maintenance
}

/// <summary>
/// A titled usage window beyond the main session and weekly ones.
/// </summary>
public record ExtraUsageWindow
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public UsageWindow Window { get; init; } = new();
}

/// <summary>
/// Represents a usage window (session or weekly).
/// </summary>
public record UsageWindow
{
    public int Used { get; init; }
    public int Limit { get; init; }
    public double? ReportedPercent { get; init; }
    public double Percent => ReportedPercent ?? (Limit > 0 ? (double)Used / Limit * 100 : 0);
    public string PercentText => $"{Percent:F0}%";
    public DateTime? ResetAt { get; init; }
    public string? ResetIn { get; init; }

    /// <summary>
    /// Length of the usage window in minutes (e.g. 300 for a 5-hour window), or 0 if unknown.
    /// </summary>
    public int WindowMinutes { get; init; }

    /// <summary>
    /// When this window's usage last changed between refreshes (null until a change has been seen).
    /// Used to show the bars that are actually moving.
    /// </summary>
    public DateTime? LastChangedAt { get; init; }

    /// <summary>Latest reset detected in this app session. Retained until the next detection; never persisted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? ResetDetectedAtUtc { get; init; }

    /// <summary>Used percent just before the reset in <see cref="ResetDetectedAtUtc"/>; null whenever that is null. Session-only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ResetFromUsedPercent { get; init; }

    /// <summary>Session-only: the allowance is not known, so there is nothing to measure the use against: no bar and no percentage, only whether
    /// the limit is reached (<see cref="Percent"/> 100).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NoMeter { get; init; }

    /// <summary>Session-only: which history this reading belongs to, when the same window can be read from sources that do not agree. Each has its own
    /// line in the charts, so a change of source never looks like use.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string HistorySource { get; init; } = string.Empty;

    /// <summary>Session-only: the use counted in this window, when it was counted here.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CountedUse? Counted { get; init; }

    /// <summary>Session-only: further facts for the window's tooltip, one a line.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Detail { get; init; } = string.Empty;

    /// <summary>
    /// How far through the window we are (0-100), or null if the window length or reset time is unknown.
    /// Compare with <see cref="Percent"/> to see whether usage is running ahead of or behind time.
    /// </summary>
    public double? ElapsedPercent =>
        Helpers.ResetTimeFormatter.ElapsedPercent(ResetAt, WindowMinutes, DateTime.UtcNow);

    /// <summary>
    /// What the usage rate so far means for the rest of the window.
    /// </summary>
    public Helpers.PaceProjection Pace =>
        Helpers.PaceCalculator.Project(Percent, WindowMinutes, ResetAt, DateTime.UtcNow);

    /// <summary>
    /// One-sentence pace summary for tooltips (empty when unknown).
    /// </summary>
    public string PaceSummary => Helpers.PaceCalculator.Summarize(Pace);
    public TimeSpan? TimeUntilReset => ResetAt.HasValue ? ResetAt.Value - DateTime.UtcNow : null;

    /// <summary>
    /// Consistent "Resets in ..." text computed from <see cref="ResetAt"/>.
    /// Falls back to the CLI's own description when no reset time is available.
    /// </summary>
    public string ResetText =>
        Helpers.ResetTimeFormatter.Format(ResetAt, DateTime.UtcNow)
        ?? (string.IsNullOrWhiteSpace(ResetIn) ? string.Empty : ResetIn.Trim());
}

/// <summary>Requests and tokens counted in the records on this PC; at least that many when some could not be read.</summary>
public sealed record CountedUse(long Requests, long Tokens, bool AtLeast)
{
    public string RequestsText => Requests.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) + More;
    public string TokensText => Helpers.CostFormatter.Tokens(Tokens) + More;
    public string Text => $"{RequestsText} {(Requests == 1 ? "request" : "requests")}, {TokensText} tokens";
    private string More => AtLeast ? "+" : string.Empty;
}

/// <summary>
/// Represents credit/cost information.
/// </summary>
public record CreditsInfo
{
    public decimal Used { get; init; }
    public decimal Limit { get; init; }
    public decimal Remaining => Limit - Used;
}
