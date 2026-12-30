using AgentsWinBar.Helpers;

namespace AgentsWinBar.Models;

/// <summary>
/// Everything the full-window dashboard shows, computed in one pass from the app's live state.
/// This is the contract between the data layer (<c>DashboardSnapshotBuilder</c> / <c>IDashboardService</c>)
/// and the dashboard window: the window only formats and draws these values, it never recomputes them.
/// All timestamps are UTC; the window converts them to local time for display.
/// </summary>
public sealed record DashboardSnapshot
{
    public DateTime GeneratedAtUtc { get; init; }
    public DashboardSummary Summary { get; init; } = new();
    public IReadOnlyList<DashboardProvider> Providers { get; init; } = [];
    /// <summary>Signed-out providers in dashboard order, including their recovery hints.</summary>
    public IReadOnlyList<DashboardProvider> SignedOutProviders => Providers.Where(p => p.AuthRequired).ToArray();
    public int SignedOutProviderCount => Providers.Count(p => p.AuthRequired);
    public DashboardDiagnostics Diagnostics { get; init; } = new();
}

/// <summary>Cross-provider headline numbers shown in the dashboard's top strip.</summary>
public sealed record DashboardSummary
{
    public DateTime? LastRefreshUtc { get; init; }
    public DateTime? NextRefreshUtc { get; init; }
    public int RefreshIntervalSeconds { get; init; }
    public int EffectiveRefreshIntervalSeconds { get; init; }
    /// <summary>Providers read faster because their tool is in use (ids, in display order).</summary>
    public IReadOnlyList<string> FasterWhileInUse { get; init; } = [];
    /// <summary>An idle provider is read faster because a window is near its limit.</summary>
    public bool FasterNearLimit { get; init; }
    /// <summary>
    /// The shortest interval the per-provider schedule allows any enabled provider (Claude alone is held to its floor
    /// whatever the user's interval); 0 when that schedule is off.
    /// </summary>
    public int MinimumRefreshIntervalSeconds { get; init; }

    public int ProviderCount { get; init; }

    /// <summary>Providers that are signed in, have no error and are not stale.</summary>
    public int HealthyProviderCount { get; init; }
    public int ErrorProviderCount { get; init; }
    public int StaleProviderCount { get; init; }

    /// <summary>Providers whose service status is an incident (minor, major, critical or maintenance).</summary>
    public int IncidentCount { get; init; }

    public int WindowCount { get; init; }
    public int WindowsAtLimit { get; init; }          // used >= UsageThresholds.Critical (90)
    public int WindowsNearLimit { get; init; }        // 75 <= used < 90
    public int WindowsAheadOfPace { get; init; }      // pace says the limit is hit before the reset

    /// <summary>The window closest to its limit (highest used percent), if any.</summary>
    public DashboardWindowRef? MostUsedWindow { get; init; }

    /// <summary>The window that resets soonest, if any.</summary>
    public DashboardWindowRef? NextResetWindow { get; init; }

    public bool CostAvailable { get; init; }
    public string CostCurrency { get; init; } = "USD";
    public decimal TotalCostToday { get; init; }
    public decimal TotalCost30Days { get; init; }
    public long TotalTokensToday { get; init; }
    public long TotalTokens30Days { get; init; }

    /// <summary>The cost period the owner picked, in days (1 is today); the range totals below cover it.</summary>
    public int CostRangeDays { get; init; } = DashboardViewSettings.DefaultRangeDays;
    public decimal TotalCostRange { get; init; }
    public long TotalTokensRange { get; init; }

    /// <summary>All providers' cost in the period just before the range, or null when any provider's data does not cover it.</summary>
    public decimal? TotalCostPreviousRange { get; init; }
}

/// <summary>A pointer to one window, for headline callouts.</summary>
public sealed record DashboardWindowRef
{
    public string ProviderId { get; init; } = string.Empty;
    public string ProviderName { get; init; } = string.Empty;
    public string WindowTitle { get; init; } = string.Empty;
    public double UsedPercent { get; init; }
    public DateTime? ResetsAtUtc { get; init; }
}

/// <summary>One provider's complete card: identity, health, every window, cost and history.</summary>
public sealed record DashboardProvider
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Plan { get; init; }
    /// <summary>Limit resets saved up; null when the provider does not say.</summary>
    public BankedResets? BankedResets { get; init; }
    /// <summary>A monthly limit on money or credits beside the windows; null when there is none or the provider does not say.</summary>
    public SpendLimit? SpendLimit { get; init; }

    /// <summary>Where the numbers came from (CLI source string, e.g. "oauth", "codex-cli", "cli").</summary>
    public string? Source { get; init; }

    public ProviderStatus? ServiceStatus { get; init; }
    public string? IncidentTitle { get; init; }
    public string? IncidentUpdateText { get; init; }
    public DateTime? IncidentUpdateAtUtc { get; init; }
    public bool IsLoading { get; init; }
    public bool IsStale { get; init; }
    public bool UsageIsStale { get; init; }
    /// <summary>Whether the retained service status came from an earlier fetch, independent of usage.</summary>
    public bool StatusIsStale { get; init; }
    /// <summary>The oldest last-success timestamp among stale kinds, or the usage timestamp when fresh.</summary>
    public DateTime? LastSuccessfulFetchUtc { get; init; }
    public DateTime? LastSuccessfulUsageFetchUtc { get; init; }
    /// <summary>The original status fetch time; null when status is missing or beyond seven-day retention.</summary>
    public DateTime? LastSuccessfulStatusFetchUtc { get; init; }
    public TimeSpan? StaleAge { get; init; }
    public string? Error { get; init; }
    /// <summary>The percentages are worked out from local records, not reported by the provider.</summary>
    public bool IsEstimate { get; init; }
    public bool AuthRequired { get; init; }
    public string? AuthHint { get; init; }
    /// <summary>The stored sign-in expired; the provider's own tool can renew it, or a new sign-in replaces it.</summary>
    public bool SignInExpired { get; init; }
    /// <summary>An additional account's folder, which its sign-in has to use; null for a main account.</summary>
    public string? AccountFolder { get; init; }
    public DateTime FetchedAtUtc { get; init; }
    /// <summary>The reading's own time when it is much older than the fetch (a cached result); otherwise null.</summary>
    public DateTime? OldReadingUtc { get; init; }
    public CreditsInfo? Credits { get; init; }
    public ApiCreditsInfo? ApiCredits { get; init; }
    /// <summary>This month's Gemini API spend from the local delegate log; set only on the gemini provider, null when no log exists.</summary>
    public GeminiApiSpendInfo? GeminiApi { get; init; }

    /// <summary>Session, weekly, tertiary, then every extra window, in that order.</summary>
    public IReadOnlyList<DashboardWindow> Windows { get; init; } = [];

    public DashboardCost? Cost { get; init; }

    /// <summary>What the usage samples say about this week: full sessions left and how last week ended; null without enough of them.</summary>
    public WeekOutlook? Week { get; init; }

    public int HistorySampleCount { get; init; }
    public DateTime? HistoryOldestUtc { get; init; }

    /// <summary>Timestamp of an active early reset (within 24h) for this provider, if any.</summary>
    public DateTime? EarlyResetAtUtc { get; init; }
    /// <summary>Provider aggregate only. Bars must read their own window's ResetDetectedAtUtc, never this value.</summary>
    public DateTime? ResetDetectedAtUtc { get; init; }
    public double? EarlyResetFromPercent { get; init; }
    public double? EarlyResetToPercent { get; init; }
}

public enum DashboardWindowKind
{
    Session,
    Weekly,
    Tertiary,
    Extra
}

/// <summary>One usage window with its pace analysis and burndown history already worked out.</summary>
public sealed record DashboardWindow
{
    /// <summary>History key: "session", "weekly", "tertiary" or "extra:&lt;id&gt;".</summary>
    public string Key { get; init; } = string.Empty;
    public DashboardWindowKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public WindowAccent Accent { get; init; }

    public double UsedPercent { get; init; }

    /// <summary>
    /// False when the provider reported no finite percent or the allowance is not known: there is no bar, and the pace
    /// stays unknown, also when the clock tick recomputes it.
    /// </summary>
    public bool UsedPercentKnown { get; init; } = true;

    /// <summary>The use counted in this window, when it was counted on this PC.</summary>
    public CountedUse? Counted { get; init; }
    /// <summary>Further facts for the window's tooltip, one a line.</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>How far through the window we are (0-100), or null when unknown.</summary>
    public double? ElapsedPercent { get; init; }
    public int WindowMinutes { get; init; }
    public DateTime? ResetsAtUtc { get; init; }
    /// <summary>Set while the weekly limit this window counts towards is used up: it cannot be used until that resets.</summary>
    public WindowLock? Lock { get; init; }

    /// <summary>"Resets in 4h 59m" style text, computed at snapshot time.</summary>
    public string ResetText { get; init; } = string.Empty;
    public DateTime? LastChangedAtUtc { get; init; }

    public PaceProjection Pace { get; init; } = new(PaceKind.Unknown);
    public string PaceSummary { get; init; } = string.Empty;

    /// <summary>Burndown for the current window (usage line, even-use guide, projection).</summary>
    public BurndownSeries History { get; init; } = new();

    /// <summary>The highest use each day, only while the graphs show days instead of the current window; else empty.</summary>
    public IReadOnlyList<DailyPeak> DailyPeaks { get; init; } = [];

    /// <summary>Timestamp of an active early reset (within 24h) for this window, if any.</summary>
    public DateTime? EarlyResetAtUtc { get; init; }
    public DateTime? ResetDetectedAtUtc { get; init; }
    public double? ResetFromUsedPercent { get; init; }
    public double? EarlyResetFromPercent { get; init; }
    public double? EarlyResetToPercent { get; init; }
}

/// <summary>Local-log cost and token totals for one provider, plus derived figures.</summary>
public sealed record DashboardCost
{
    public string? StaleReason { get; init; }
    public bool IsStale { get; init; }
    public DateTime? LastSuccessfulFetchUtc { get; init; }
    public TimeSpan? StaleAge { get; init; }
    public string Currency { get; init; } = "USD";
    public decimal TodayCost { get; init; }
    public long TodayTokens { get; init; }
    public decimal Last30DaysCost { get; init; }
    public long Last30DaysTokens { get; init; }

    /// <summary>"listPriceEstimate" and similar: how the costs were derived.</summary>
    public string? Provenance { get; init; }
    public DateTime CapturedAtUtc { get; init; }
    public CostCoverage Coverage { get; init; } = new();

    // Token breakdown summed over the range
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public long CacheReadTokens { get; init; }
    public long CacheCreationTokens { get; init; }
    public long ReasoningTokens { get; init; }

    /// <summary>One entry per calendar day of the range (at least seven), zero-filled, oldest first.</summary>
    public IReadOnlyList<DailyCost> Daily { get; init; } = [];

    /// <summary>Models by cost over the range (unpriced models last), up to eight.</summary>
    public IReadOnlyList<ModelCost> TopModels { get; init; } = [];

    /// <summary>Average cost per day over the days in the range that had any usage (null when none).</summary>
    public decimal? AverageDailyCost { get; init; }
    public DailyCost? PeakDay { get; init; }

    /// <summary>The cost period in days (1 is today). <see cref="Daily"/>, the token mix and <see cref="TopModels"/> cover it.</summary>
    public int RangeDays { get; init; } = DashboardViewSettings.DefaultRangeDays;
    public decimal RangeCost { get; init; }
    public long RangeTokens { get; init; }

    /// <summary>Cost in the period of the same length just before the range; null when the data does not reach back that far.</summary>
    public decimal? PreviousRangeCost { get; init; }

    /// <summary>The first day with data when the range reaches back before it (the totals then cover less than the range); else null.</summary>
    public DateOnly? RangeCoveredFrom { get; init; }

    /// <summary>
    /// The day of the first use when that is inside the range and known to be the first: the range is covered in full, but a plan's price
    /// only counts from here. Else null.
    /// </summary>
    public DateOnly? RangeFirstUse { get; init; }
}

/// <summary>App-level facts for the dashboard's diagnostics panel.</summary>
public sealed record DashboardDiagnostics
{
    public string? AppVersion { get; init; }
    public string? CliVersion { get; init; }
    public bool? CliAvailable { get; init; }
    public string? WslDistro { get; init; }
    public string SettingsPath { get; init; } = string.Empty;

    public string Theme { get; init; } = string.Empty;
    public int RefreshIntervalSeconds { get; init; }
    public int EffectiveRefreshIntervalSeconds { get; init; }
    public int CacheExpiryMinutes { get; init; }
    public int WslCommandTimeoutSeconds { get; init; }
    public int CliProviderTimeoutSeconds { get; init; }
    public int StandardProviderTimeoutSeconds { get; init; }

    public bool OverlayEnabled { get; init; }
    public bool TaskbarStripEnabled { get; init; }
    public bool AlertsEnabled { get; init; }
    public bool CostTotalsEnabled { get; init; }
    public bool DeveloperModeEnabled { get; init; }
    public bool StartWithWindows { get; init; }

    public int HistorySampleCount { get; init; }
    public DateTime? HistoryOldestUtc { get; init; }
    public DateTime? HistoryNewestUtc { get; init; }
    public long HistoryFileBytes { get; init; }

    /// <summary>Most recent first, capped (about 40).</summary>
    public IReadOnlyList<DashboardRefreshEntry> RecentRefreshes { get; init; } = [];

    /// <summary>Alerts raised this session, most recent first, capped (about 20).</summary>
    public IReadOnlyList<DashboardAlertEntry> RecentAlerts { get; init; } = [];

    public IReadOnlyList<DashboardCostCacheEntry> CostCache { get; init; } = [];

    public IReadOnlyList<DashboardProviderRecord> Records { get; init; } = [];
}

/// <summary>What one account's figures rest on: its stored usage samples, and when its logs were scanned and how much of them had a price.</summary>
public sealed record DashboardProviderRecord(string Name, int Samples, DateTime? SamplesSinceUtc, DateTime? CostScannedAtUtc, CostCoverage? CostCoverage);

/// <summary>The outcome of fetching one provider during a refresh.</summary>
public sealed record DashboardRefreshEntry
{
    public DateTime TimestampUtc { get; init; }
    public string ProviderId { get; init; } = string.Empty;
    public bool Success { get; init; }
    public int DurationMs { get; init; }

    /// <summary>The error text when the fetch failed; null on success.</summary>
    public string? Message { get; init; }
}

public sealed record DashboardAlertEntry
{
    public DateTime TimestampUtc { get; init; }
    public string ProviderId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed record DashboardCostCacheEntry
{
    public string ProviderId { get; init; } = string.Empty;
    public DateTime? LastAttemptUtc { get; init; }
    public bool HasData { get; init; }
}
