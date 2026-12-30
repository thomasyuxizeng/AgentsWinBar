using AgentsWinBar.Models;
using AgentsWinBar.Services;

namespace AgentsWinBar.Helpers;

/// <summary>Captured state for a deterministic, UI-independent dashboard projection.</summary>
public sealed record DashboardInputs
{
    public IReadOnlyList<UsageData> Providers { get; init; } = [];
    public AppSettings Settings { get; init; } = new();
    public ApiCreditsInfo? ApiCredits { get; init; }
    public GeminiApiSpendInfo? GeminiApi { get; init; }
    public IReadOnlyList<UsageHistorySample> HistorySamples { get; init; } = [];
    public long HistoryFileBytes { get; init; }
    public DateTime NowUtc { get; init; }
    public DateTime? LastRefreshUtc { get; init; }
    public DateTime? NextRefreshUtc { get; init; }
    public TimeSpan? EffectiveRefreshInterval { get; init; }
    /// <summary>Which providers refresh faster right now (the per-provider schedule).</summary>
    public RefreshCadence RefreshCadence { get; init; } = RefreshCadence.None;
    public string? CliVersion { get; init; }
    public bool? CliAvailable { get; init; }
    public string? WslDistro { get; init; }
    public string? AppVersion { get; init; }
    public string SettingsPath { get; init; } = string.Empty;
    public IReadOnlyList<DashboardRefreshEntry> RecentRefreshes { get; init; } = [];
    public IReadOnlyList<DashboardAlertEntry> RecentAlerts { get; init; } = [];
    public IReadOnlyList<DashboardCostCacheEntry> CostCache { get; init; } = [];
    public ICostLedger? CostLedger { get; init; }
    public IEarlyResetStore? EarlyResetStore { get; init; }
    public IReadOnlyList<EarlyReset>? EarlyResets { get; init; }
}

public static class DashboardSnapshotBuilder
{
    public static DashboardSnapshot Build(DashboardInputs inputs)
    {
        var settings = inputs.Settings ?? new();
        var timeouts = settings.Timeouts ?? new();
        var now = Utc(inputs.NowUtc);
        var activeResets = (inputs.EarlyResets ?? inputs.EarlyResetStore?.GetActive(now) ?? [])
            .OfType<EarlyReset>().ToArray();
        var resetsByProvider = activeResets.ToLookup(r => r.Provider, StringComparer.OrdinalIgnoreCase);
        var sampleCount = 0;
        DateTime? allOldestUtc = null;
        DateTime? allNewestUtc = null;
        Dictionary<string, List<UsageHistorySample>>? byProvider = null;
        if (inputs.HistorySamples != null)
        {
            foreach (var s in inputs.HistorySamples)
            {
                if (s == null) continue;
                sampleCount++;
                var ts = Utc(s.Timestamp);
                if (!allOldestUtc.HasValue || ts < allOldestUtc.Value) allOldestUtc = ts;
                if (!allNewestUtc.HasValue || ts > allNewestUtc.Value) allNewestUtc = ts;
                byProvider ??= new Dictionary<string, List<UsageHistorySample>>(StringComparer.OrdinalIgnoreCase);
                var key = s.Provider ?? string.Empty;
                if (!byProvider.TryGetValue(key, out var list))
                {
                    list = [];
                    byProvider[key] = list;
                }
                list.Add(s);
            }
        }
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.Local));
        var rangeDays = settings.Dashboard is { } view && DashboardViewSettings.RangeChoices.Contains(view.CostRangeDays)
            ? view.CostRangeDays : DashboardViewSettings.DefaultRangeDays;
        // What the DeepSeek routes count themselves, which the scan of Claude's logs has too
        var routeDays = (inputs.Providers ?? []).OfType<UsageData>().Where(p => p.Cost != null && DeepSeekReadings.IsRoute(p.Provider)).SelectMany(p =>
            WithLedger(p.Cost!, inputs.CostLedger, p.Provider, today).Daily.Where(d => d.Date > today.AddDays(-LiveDays))
                .Concat(inputs.CostLedger == null || rangeDays * 2 <= LiveDays ? [] : LedgerDays(inputs.CostLedger, p.Provider,
                    today.AddDays(1 - rangeDays * 2), today.AddDays(-LiveDays)).Values)).ToLookup(d => d.Date);
        var providers = (inputs.Providers ?? []).OfType<UsageData>().Select(original =>
        {
            var data = original;
            // Attached status can outlive the service cache while the app remains open.
            if (data.ServiceStatus != null)
            {
                var statusAt = CacheRetention.StatusFetchedAt(data);
                data = CacheRetention.IsRetained(statusAt, now)
                    ? data with { LastSuccessfulStatusFetch = statusAt > now ? now : statusAt }
                    : data with { ServiceStatus = null, LastSuccessfulStatusFetch = null, StatusIsStale = false };
            }
            var id = data.Provider ?? string.Empty;
            var baseId = AccountKey.IsAdditional(id) ? AccountKey.Provider(id) : id.ToLowerInvariant();
            var providerResets = resetsByProvider[id].ToArray();
            var resetsByWindow = providerResets.ToLookup(r => r.WindowKey, StringComparer.OrdinalIgnoreCase);
            List<UsageHistorySample>? historyList = null;
            byProvider?.TryGetValue(id, out historyList);
            IReadOnlyList<UsageHistorySample> history = historyList ?? (IReadOnlyList<UsageHistorySample>)[];
            DateTime? providerOldestUtc = null;
            if (historyList != null)
            {
                foreach (var s in historyList)
                {
                    var ts = Utc(s.Timestamp);
                    if (!providerOldestUtc.HasValue || ts < providerOldestUtc.Value) providerOldestUtc = ts;
                }
            }
            var extras = (data.ExtraWindows ?? []).OfType<ExtraUsageWindow>()
                .Select(e => e with { Title = e.Title ?? string.Empty }).ToArray();
            var ambiguousKeys = extras.GroupBy(UsageHistoryStore.ExtraWindowKey)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            var windows = new List<DashboardWindow>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var oldReading = DataAge.OldReadingUtc(Utc(data.FetchedAt), data.DataUpdatedAt);
            var fresh = oldReading == null && !data.UsageIsStale && !data.AuthRequired && !data.SignInExpired;
            void Add(string key, DashboardWindowKind kind, string title, UsageWindow? window)
            {
                if (window == null) return;
                var historyKey = key;
                var suffix = 2;
                while (!keys.Add(key)) key = $"{historyKey}#{suffix++}";
                var percent = double.IsFinite(window.Percent) ? Math.Max(0, window.Percent) : 0;
                var known = double.IsFinite(window.Percent) && !window.NoMeter;
                var pace = known
                    ? PaceCalculator.Project(percent, window.WindowMinutes, window.ResetAt, now)
                    : new PaceProjection(PaceKind.Unknown);
                var seriesKey = UsageHistoryStore.WindowKey(historyKey, window);
                var windowReset = resetsByWindow[historyKey].OrderByDescending(r => r.DetectedAtUtc).FirstOrDefault();
                windows.Add(new DashboardWindow
                {
                    Key = key, Kind = kind, Title = title,
                    Accent = kind is DashboardWindowKind.Session or DashboardWindowKind.Weekly
                        ? WindowAccent.None : WindowAccents.FromTitle(title),
                    UsedPercent = percent, UsedPercentKnown = known, Counted = window.Counted, Detail = window.Detail,
                    ElapsedPercent = ResetTimeFormatter.ElapsedPercent(window.ResetAt, window.WindowMinutes, now),
                    WindowMinutes = window.WindowMinutes, ResetsAtUtc = Utc(window.ResetAt),
                    ResetText = ResetTimeFormatter.Format(window.ResetAt, now) ?? window.ResetIn?.Trim() ?? string.Empty,
                    LastChangedAtUtc = Utc(window.LastChangedAt), Pace = pace,
                    PaceSummary = PaceCalculator.Summarize(pace),
                    // Duplicate source keys cannot identify which window produced a sample.
                    History = BurndownBuilder.Build(ambiguousKeys.Contains(historyKey)
                        ? [] : history.Where(s => s.WindowKey == seriesKey), window, now, forecast: fresh),
                    DailyPeaks = settings.Dashboard is { GraphsByDay: true, ShowGraphs: true } && !ambiguousKeys.Contains(historyKey)
                        ? DailyPeakBuilder.Build(history.Where(s => s.WindowKey == seriesKey), today, DailyPeakBuilder.Days(rangeDays), TimeZoneInfo.Local) : [],
                    EarlyResetAtUtc = windowReset != null ? Utc(windowReset.DetectedAtUtc) : null,
                    ResetDetectedAtUtc = Utc(window.ResetDetectedAtUtc),
                    ResetFromUsedPercent = window.ResetFromUsedPercent,
                    EarlyResetFromPercent = windowReset?.PreviousPercent,
                    EarlyResetToPercent = windowReset?.CurrentPercent
                });
            }
            // Labels on UsageData require a non-null provider id.
            var labeled = data with { Provider = id };
            Add("session", DashboardWindowKind.Session, labeled.SessionLabel, data.Session);
            Add("weekly", DashboardWindowKind.Weekly, labeled.WeeklyLabel, data.Weekly);
            Add("tertiary", DashboardWindowKind.Tertiary, labeled.TertiaryLabel, data.Tertiary);
            foreach (var extra in extras)
                Add(UsageHistoryStore.ExtraWindowKey(extra), DashboardWindowKind.Extra, extra.Title, extra.Window);
            var lockable = WindowLocks.Apply(windows, now, UsageStaleness.OldReadingUtc(data) ?? oldReading);
            var cost = CacheRetention.RetainedCost(data.Cost, now) is { } raw
                ? raw with { Daily = (raw.Daily ?? []).OfType<DailyCost>().ToArray() } : null;
            if (cost != null) cost = WithLedger(cost, inputs.CostLedger, id, today);
            // Its sessions are listed, but none of their use was ever read
            if (cost is { FirstSession: not null, Daily.Count: 0 } && inputs.CostLedger?.GetLifetime(id)?.ByProvider?.ContainsKey(id) != true) cost = null;
            var overlap = string.Equals(id, "claude", StringComparison.OrdinalIgnoreCase);
            if (cost != null && overlap) cost = SpendOverlap.Without(cost, routeDays, today);
            var usageAt = Utc(data.LastSuccessfulFetch) ?? (data.HasUsage ? Utc(data.FetchedAt) : (DateTime?)null);
            var staleTimes = new List<DateTime>();
            if (data.UsageIsStale && usageAt.HasValue) staleTimes.Add(usageAt.Value);
            if (data.StatusIsStale && data.LastSuccessfulStatusFetch.HasValue) staleTimes.Add(Utc(data.LastSuccessfulStatusFetch.Value));
            if (cost?.IsStale == true) staleTimes.Add(Utc(cost.LastSuccessfulFetch ?? cost.FetchedAt));
            var lastSuccess = staleTimes.Count > 0 ? staleTimes.Min() : oldReading ?? usageAt;
            var status = data.ServiceStatus;
            var hasIncident = status != null && status.Indicator != ProviderStatusIndicator.None;
            var incidentTitle = hasIncident && !string.IsNullOrWhiteSpace(status!.IncidentTitle) ? status.IncidentTitle : null;
            var incidentUpdateText = hasIncident && !string.IsNullOrWhiteSpace(status!.LatestUpdateText) ? status.LatestUpdateText : null;
            var incidentUpdateAtUtc = hasIncident ? Utc(status!.LatestUpdateAt) : null;
            var mostRecentProviderReset = providerResets.OrderByDescending(r => r.DetectedAtUtc).FirstOrDefault();
            return new DashboardProvider
            {
                // An additional account's id is its key ("gemini:<id>"): named after its provider plus the user's label
                Id = id, DisplayName = WithAccount(baseId switch
                { "claude" => "Claude", "codex" => "Codex", "gemini" => "Gemini", _ => DeepSeekReadings.IsDeepSeek(id) ? "DeepSeek" : id }, data.AccountLabel),
                Plan = PlanNameFormatter.Display(data.Plan), Source = data.Status, ServiceStatus = data.ServiceStatus,
                IncidentTitle = incidentTitle, IncidentUpdateText = incidentUpdateText,
                IncidentUpdateAtUtc = incidentUpdateAtUtc,
                IsLoading = data.IsLoading, IsEstimate = data.IsEstimate,
                AuthRequired = data.AuthRequired,
                AuthHint = AccountKey.IsValidProvider(id) ? data.AuthRequired ? AuthFailureDetector.GetSignInHint(id)
                    : data.SignInExpired ? SignInStatus.Text(id, SignInState.Expired) : null : null,
                SignInExpired = data.SignInExpired,
                AccountFolder = AccountKey.IsAdditional(id) ? settings.Providers.Where(p => p != null).SelectMany(p => (p.AdditionalAccounts ?? [])
                    .Where(a => a != null && string.Equals($"{p.Id}:{a.Id}", id, StringComparison.OrdinalIgnoreCase))).FirstOrDefault()?.Home : null,
                IsStale = data.UsageIsStale || data.StatusIsStale || cost?.IsStale == true || now - Utc(data.FetchedAt) > TimeSpan.FromMinutes(5) || oldReading != null,
                UsageIsStale = data.UsageIsStale, StatusIsStale = data.StatusIsStale,
                LastSuccessfulFetchUtc = lastSuccess, LastSuccessfulUsageFetchUtc = usageAt,
                LastSuccessfulStatusFetchUtc = Utc(data.LastSuccessfulStatusFetch),
                StaleAge = lastSuccess.HasValue ? Age(now, lastSuccess.Value) : null,
                Error = data.Error, FetchedAtUtc = Utc(data.FetchedAt), OldReadingUtc = oldReading, Credits = data.Credits,
                ApiCredits = string.Equals(id, "claude", StringComparison.OrdinalIgnoreCase) ? inputs.ApiCredits : null,
                GeminiApi = string.Equals(id, "gemini", StringComparison.OrdinalIgnoreCase) ? inputs.GeminiApi : null,
                Windows = lockable, BankedResets = data.BankedResets, SpendLimit = data.SpendLimit,
                Cost = settings.ShowCostTotals && cost?.HasData == true ? BuildCost(cost, today, now, rangeDays,
                    ProviderConstants.IsValidProvider(id) || DeepSeekReadings.IsRoute(id) ? inputs.CostLedger : null, id,
                    overlap ? day => SpendOverlap.Without(day, routeDays) : null) : null,
                Week = WeekOutlookCalculator.Build(history, data.Session, data.Weekly, now),
                HistorySampleCount = history.Count, HistoryOldestUtc = providerOldestUtc,
                EarlyResetAtUtc = mostRecentProviderReset != null ? Utc(mostRecentProviderReset.DetectedAtUtc) : null,
                ResetDetectedAtUtc = windows.Select(w => w.ResetDetectedAtUtc).Max(),
                EarlyResetFromPercent = mostRecentProviderReset?.PreviousPercent,
                EarlyResetToPercent = mostRecentProviderReset?.CurrentPercent
            };
        }).ToArray();
        var refs = providers.SelectMany(p => p.Windows.Select(w => (Window: w, Ref: new DashboardWindowRef
        {
            ProviderId = p.Id, ProviderName = p.DisplayName, WindowTitle = w.Title,
            UsedPercent = w.UsedPercent, ResetsAtUtc = w.ResetsAtUtc
        }))).ToArray();
        var costs = providers.Select(p => p.Cost).OfType<DashboardCost>().ToArray();
        var lastRefresh = Utc(inputs.LastRefreshUtc);
        var effectiveIntervalSeconds = inputs.EffectiveRefreshInterval.HasValue
            ? (int)Math.Clamp(inputs.EffectiveRefreshInterval.Value.TotalSeconds, 0, int.MaxValue)
            : settings.RefreshIntervalSeconds;
        return new DashboardSnapshot
        {
            GeneratedAtUtc = now, Providers = providers,
            Summary = new DashboardSummary
            {
                LastRefreshUtc = lastRefresh, NextRefreshUtc = Utc(inputs.NextRefreshUtc),
                RefreshIntervalSeconds = settings.RefreshIntervalSeconds,
                EffectiveRefreshIntervalSeconds = effectiveIntervalSeconds, ProviderCount = providers.Length,
                FasterWhileInUse = inputs.RefreshCadence.ActiveProviders, FasterNearLimit = inputs.RefreshCadence.NearLimit,
                MinimumRefreshIntervalSeconds = (int)Math.Clamp(inputs.RefreshCadence.Floor.TotalSeconds, 0, int.MaxValue),
                HealthyProviderCount = providers.Count(p => !p.AuthRequired && string.IsNullOrEmpty(p.Error) && !p.IsStale),
                ErrorProviderCount = providers.Count(p => !p.AuthRequired && !string.IsNullOrEmpty(p.Error)),
                StaleProviderCount = providers.Count(p => !p.AuthRequired && p.IsStale),
                IncidentCount = providers.Count(p => ProviderStatusPresentation.IsIncident(p.ServiceStatus)),
                WindowCount = refs.Length, WindowsAtLimit = refs.Count(w => w.Window.UsedPercent >= UsageThresholds.Critical),
                WindowsNearLimit = refs.Count(w => w.Window.UsedPercent is >= UsageThresholds.Warning and < UsageThresholds.Critical),
                WindowsAheadOfPace = refs.Count(w => w.Window.Pace.Kind == PaceKind.WillRunOut),
                MostUsedWindow = refs.OrderByDescending(w => w.Window.UsedPercent).Select(w => w.Ref).FirstOrDefault(),
                NextResetWindow = refs.Where(w => w.Window.ResetsAtUtc > now)
                    .OrderBy(w => w.Window.ResetsAtUtc).Select(w => w.Ref).FirstOrDefault(),
                CostAvailable = costs.Length > 0, CostCurrency = costs.FirstOrDefault()?.Currency ?? "USD",
                TotalCostToday = costs.Sum(c => c.TodayCost), TotalCost30Days = costs.Sum(c => c.Last30DaysCost),
                TotalTokensToday = costs.Sum(c => c.TodayTokens), TotalTokens30Days = costs.Sum(c => c.Last30DaysTokens),
                CostRangeDays = rangeDays, TotalCostRange = costs.Sum(c => c.RangeCost), TotalTokensRange = costs.Sum(c => c.RangeTokens),
                TotalCostPreviousRange = costs.Length > 0 && costs.All(c => c.PreviousRangeCost.HasValue)
                    ? costs.Sum(c => c.PreviousRangeCost!.Value) : null
            },
            Diagnostics = new DashboardDiagnostics
            {
                AppVersion = inputs.AppVersion, CliVersion = inputs.CliVersion, CliAvailable = inputs.CliAvailable,
                WslDistro = inputs.WslDistro, SettingsPath = inputs.SettingsPath ?? string.Empty,
                Theme = settings.Theme.ToString(), RefreshIntervalSeconds = settings.RefreshIntervalSeconds,
                EffectiveRefreshIntervalSeconds = effectiveIntervalSeconds,
                CacheExpiryMinutes = settings.CacheExpiryMinutes, WslCommandTimeoutSeconds = timeouts.WslCommandTimeoutSeconds,
                CliProviderTimeoutSeconds = timeouts.CliProviderTimeoutSeconds,
                StandardProviderTimeoutSeconds = timeouts.StandardProviderTimeoutSeconds,
                OverlayEnabled = settings.AlwaysOnOverlayEnabled, TaskbarStripEnabled = settings.TaskbarDisplayEnabled,
                AlertsEnabled = settings.AlertsEnabled, CostTotalsEnabled = settings.ShowCostTotals,
                DeveloperModeEnabled = settings.DeveloperModeEnabled, StartWithWindows = settings.StartWithWindows,
                HistorySampleCount = sampleCount, HistoryOldestUtc = allOldestUtc,
                HistoryNewestUtc = allNewestUtc,
                HistoryFileBytes = Math.Max(0, inputs.HistoryFileBytes),
                RecentRefreshes = (inputs.RecentRefreshes ?? []).OfType<DashboardRefreshEntry>()
                    .OrderByDescending(e => Utc(e.TimestampUtc)).Take(40).ToArray(),
                RecentAlerts = (inputs.RecentAlerts ?? []).OfType<DashboardAlertEntry>()
                    .OrderByDescending(e => Utc(e.TimestampUtc)).Take(20).ToArray(),
                CostCache = (inputs.CostCache ?? []).ToArray(),
                Records = providers.Select(p => new DashboardProviderRecord(p.DisplayName, p.HistorySampleCount, p.HistoryOldestUtc,
                    p.Cost?.CapturedAtUtc, p.Cost?.Coverage)).ToArray()
            }
        };
    }

    /// <summary>Days the live scan covers: the logs behind it reach back 30 days; anything older comes from the cost ledger.</summary>
    private const int LiveDays = 30;

    /// <summary>
    /// Cost figures over the owner's period (<paramref name="rangeDays"/>, 1 is today) and the period of the same length
    /// before it, for the comparison. The last 30 days come from the scan (already merged with the ledger); older days
    /// come only from the cost <paramref name="ledger"/>, which counts from its first record (a quiet day after it is a
    /// real zero): before that nothing is known, so a range reaching further back says from when it counts, and no
    /// comparison is made. When the source knows its first use (<see cref="CostData.FirstSession"/>) and that is on record, the days before
    /// are real zeros too. <paramref name="adjust"/> is applied to the ledger's days.
    /// </summary>
    private static DashboardCost BuildCost(CostData cost, DateOnly today, DateTime now, int rangeDays, ICostLedger? ledger, string provider,
        Func<DailyCost, DailyCost>? adjust = null)
    {
        var series = CostSeriesBuilder.Daily(cost, today, LiveDays).ToList();
        // A reading with 30-day totals but no days (an older CLI answer) cannot say what a week cost: show its 30 days
        if (rangeDays is > 1 and not LiveDays && (cost.Last30DaysCostUSD > 0 || cost.Last30DaysTokens > 0) &&
            series.All(d => d.TotalCost <= 0 && d.TotalTokens <= 0))
            rangeDays = LiveDays;
        var knownFrom = series[0].Date;
        decimal olderCost = 0;
        long olderTokens = 0;
        DateOnly? firstRecord = rangeDays * 2 > LiveDays || cost.FirstSession != null
            ? ledger?.GetLifetime(provider)?.ByProvider?.GetValueOrDefault(provider)?.FirstDayWithData : null;
        DateOnly? firstUse = cost.FirstSession is { } session &&
            cost.Daily.Select(d => (DateOnly?)d.Date).Append(firstRecord).Min() is { } first && first <= session ? first : null;
        if (rangeDays * 2 > LiveDays && (firstRecord < knownFrom || firstUse != null))
        {
            var from = today.AddDays(1 - rangeDays * 2);
            var to = knownFrom.AddDays(-1);
            var recorded = ledger == null ? [] : LedgerDays(ledger, provider, from, to);
            knownFrom = firstUse == null && firstRecord > from ? firstRecord.Value : from;
            var older = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i))
                .Select(date => recorded.TryGetValue(date, out var d) ? adjust?.Invoke(d) ?? d : new DailyCost { Date = date }).ToList();
            var rangeStartOlder = today.AddDays(1 - rangeDays);
            olderCost = older.Where(d => d.Date >= rangeStartOlder).Sum(d => d.TotalCost);
            olderTokens = older.Where(d => d.Date >= rangeStartOlder).Sum(d => d.TotalTokens);
            series.InsertRange(0, older);
        }

        var rangeStart = today.AddDays(1 - rangeDays);
        var inRange = series.Where(d => d.Date >= rangeStart && d.Date <= today).ToArray();
        var previousStart = rangeStart.AddDays(-rangeDays);
        decimal? previous = knownFrom <= previousStart
            ? series.Where(d => d.Date >= previousStart && d.Date < rangeStart).Sum(d => d.TotalCost) : null;
        var (rangeCost, rangeTokens) = rangeDays switch
        {
            1 => (Math.Max(0, cost.TodayCostUSD), Math.Max(0, cost.TodayTokens)),
            LiveDays => (Math.Max(0, cost.Last30DaysCostUSD), Math.Max(0, cost.Last30DaysTokens)),
            > LiveDays => (Math.Max(0, cost.Last30DaysCostUSD) + olderCost, Math.Max(0, cost.Last30DaysTokens) + olderTokens),
            _ => (inRange.Sum(d => d.TotalCost), inRange.Sum(d => d.TotalTokens))
        };
        var active = inRange.Where(d => d.TotalTokens > 0 || d.TotalCost > 0 || d.InputTokens > 0 ||
            d.OutputTokens > 0 || d.CacheReadTokens > 0 || d.CacheCreationTokens > 0 || d.ReasoningTokens > 0 ||
            d.ModelBreakdowns.Any(m => m.TotalTokens > 0 || m.Cost > 0)).ToArray();
        // The chart always shows at least a week, so "today" still has days around it to compare with
        var chartDays = Math.Max(7, rangeDays);
        return new DashboardCost
        {
            IsStale = cost.IsStale, StaleReason = cost.StaleReason, LastSuccessfulFetchUtc = Utc(cost.LastSuccessfulFetch ?? cost.FetchedAt),
            StaleAge = Age(now, Utc(cost.LastSuccessfulFetch ?? cost.FetchedAt)),
            Currency = cost.CurrencyCode, TodayCost = Math.Max(0, cost.TodayCostUSD), TodayTokens = Math.Max(0, cost.TodayTokens),
            Last30DaysCost = Math.Max(0, cost.Last30DaysCostUSD), Last30DaysTokens = Math.Max(0, cost.Last30DaysTokens),
            Provenance = cost.Provenance, CapturedAtUtc = Utc(cost.FetchedAt), Coverage = cost.Coverage,
            Daily = series.Skip(Math.Max(0, series.Count - chartDays)).ToArray(),
            TopModels = CostSeriesBuilder.TopModels(inRange, 8),
            InputTokens = inRange.Sum(d => d.InputTokens), OutputTokens = inRange.Sum(d => d.OutputTokens),
            CacheReadTokens = inRange.Sum(d => d.CacheReadTokens), CacheCreationTokens = inRange.Sum(d => d.CacheCreationTokens),
            ReasoningTokens = inRange.Sum(d => d.ReasoningTokens),
            AverageDailyCost = active.Length == 0 ? null : active.Average(d => d.TotalCost),
            PeakDay = active.OrderByDescending(d => d.TotalCost).FirstOrDefault(),
            RangeDays = rangeDays, RangeCost = rangeCost, RangeTokens = rangeTokens, PreviousRangeCost = previous,
            RangeCoveredFrom = knownFrom > rangeStart ? knownFrom : null, RangeFirstUse = firstUse > rangeStart ? firstUse : null
        };
    }

    private static CostData WithLedger(CostData cost, ICostLedger? ledger, string provider, DateOnly today)
    {
        if (ledger == null) return cost;
        var readingDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Utc(cost.LastSuccessfulFetch ?? cost.FetchedAt), TimeZoneInfo.Local));
        return cost.WithLedgerLast30Days(ledger.GetLast30Days(provider, today), today, readingDay);
    }

    private static Dictionary<DateOnly, DailyCost> LedgerDays(ICostLedger ledger, string provider, DateOnly from, DateOnly to) =>
        (ledger.GetRange(provider, from, to)?.Days ?? []).Where(d => d is { HasLedgerRecord: true } && d.Date >= from && d.Date <= to)
            .GroupBy(d => d.Date).ToDictionary(g => g.Key, g => FromLedger(g.First()));

    private static DailyCost FromLedger(CostLedgerDayStatus d) => new()
    {
        Date = d.Date, TotalCost = Math.Max(0, d.CostUSD), TotalTokens = Math.Max(0, d.TotalTokens),
        InputTokens = Math.Max(0, d.InputTokens), OutputTokens = Math.Max(0, d.OutputTokens),
        CacheReadTokens = Math.Max(0, d.CacheReadTokens), CacheCreationTokens = Math.Max(0, d.CacheWriteTokens),
        ReasoningTokens = Math.Max(0, d.ReasoningTokens),
        ModelBreakdowns = (d.Models ?? []).OfType<CostLedgerModelEntry>()
            .Select(m => new ModelCost { ModelName = m.ModelName, Cost = m.CostUSD, TotalTokens = m.TotalTokens }).ToArray()
    };

    private static TimeSpan Age(DateTime now, DateTime fetchedAt) => now > fetchedAt ? now - fetchedAt : TimeSpan.Zero;
    private static DateTime? Utc(DateTime? value) => value.HasValue ? DashboardValues.Utc(value.Value) : null;
    private static DateTime Utc(DateTime value) => DashboardValues.Utc(value);

    private static string WithAccount(string name, string? accountLabel) =>
        string.IsNullOrWhiteSpace(accountLabel) ? name : $"{name} · {accountLabel}";
}
