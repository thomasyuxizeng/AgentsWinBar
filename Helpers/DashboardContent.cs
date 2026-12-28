using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>Ordered content equality for snapshot records whose lists otherwise compare by identity.</summary>
public static class DashboardContent
{
    public static bool ProviderEquals(DashboardProvider? a, DashboardProvider? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { Windows = b.Windows, Cost = b.Cost, GeminiApi = b.GeminiApi } == b &&
        SequenceEquals(a.Windows, b.Windows, WindowEquals) && CostEquals(a.Cost, b.Cost) &&
        GeminiApiEquals(a.GeminiApi, b.GeminiApi);

    public static bool GeminiApiEquals(GeminiApiSpendInfo? a, GeminiApiSpendInfo? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { Models = b.Models } == b &&
        a.Models.SequenceEqual(b.Models);

    public static bool WindowEquals(DashboardWindow? a, DashboardWindow? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { History = b.History, DailyPeaks = b.DailyPeaks } == b && SeriesEquals(a.History, b.History) && a.DailyPeaks.SequenceEqual(b.DailyPeaks);

    public static bool SeriesEquals(BurndownSeries? a, BurndownSeries? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { Usage = b.Usage, Projection = b.Projection } == b &&
        a.Usage.SequenceEqual(b.Usage) && a.Projection.SequenceEqual(b.Projection);

    public static bool CostEquals(DashboardCost? a, DashboardCost? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { Daily = b.Daily, TopModels = b.TopModels, PeakDay = b.PeakDay } == b &&
        SequenceEquals(a.Daily, b.Daily, DailyEquals) && a.TopModels.SequenceEqual(b.TopModels) && DailyEquals(a.PeakDay, b.PeakDay);

    public static bool CostContentEquals(DashboardCost? a, DashboardCost? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { StaleAge = b.StaleAge, Daily = b.Daily, TopModels = b.TopModels, PeakDay = b.PeakDay } == b &&
        SequenceEquals(a.Daily, b.Daily, DailyEquals) && a.TopModels.SequenceEqual(b.TopModels) && DailyEquals(a.PeakDay, b.PeakDay);

    public static bool DailyEquals(DailyCost? a, DailyCost? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { ModelBreakdowns = b.ModelBreakdowns } == b && a.ModelBreakdowns.SequenceEqual(b.ModelBreakdowns);

    public static bool DiagnosticsEquals(DashboardDiagnostics? a, DashboardDiagnostics? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { RecentRefreshes = b.RecentRefreshes, RecentAlerts = b.RecentAlerts, CostCache = b.CostCache, Records = b.Records } == b &&
        a.RecentRefreshes.SequenceEqual(b.RecentRefreshes) && a.RecentAlerts.SequenceEqual(b.RecentAlerts) &&
        a.CostCache.SequenceEqual(b.CostCache) && a.Records.SequenceEqual(b.Records);

    public static bool SequenceEquals<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, T, bool> equals)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++) if (!equals(a[i], b[i])) return false;
        return true;
    }

    public static bool GraphWindowEquals(DashboardWindow? a, DashboardWindow? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        string.Equals(a.Key, b.Key, StringComparison.Ordinal) &&
        string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
        a.Accent == b.Accent &&
        SeriesEquals(a.History, b.History) && a.DailyPeaks.SequenceEqual(b.DailyPeaks);

    public static bool GraphCostEquals(DashboardCost? a, DashboardCost? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        string.Equals(a.Currency, b.Currency, StringComparison.Ordinal) &&
        SequenceEquals(a.Daily, b.Daily, DailyEquals);

    /// <summary>The windows with a percentage to chart.</summary>
    public static IReadOnlyList<DashboardWindow> GraphWindows(DashboardProvider provider) => provider.Windows.Where(w => w.UsedPercentKnown).ToList();

    /// <summary>False for a DeepSeek route with nothing that can be measured. A signed-in provider keeps its place, as its windows come back.</summary>
    public static bool HasGraphs(DashboardProvider provider) => !DeepSeekReadings.IsDeepSeek(provider.Id) || GraphWindows(provider).Count > 0;

    public static bool GraphProviderEquals(DashboardProvider? a, DashboardProvider? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        string.Equals(a.Id, b.Id, StringComparison.Ordinal) &&
        string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal) &&
        SequenceEquals(GraphWindows(a), GraphWindows(b), GraphWindowEquals) &&
        GraphCostEquals(a.Cost, b.Cost);

    public static bool WindowStaticEquals(DashboardWindow? a, DashboardWindow? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { ElapsedPercent = b.ElapsedPercent, ResetText = b.ResetText, Pace = b.Pace, PaceSummary = b.PaceSummary, History = b.History, DailyPeaks = b.DailyPeaks } == b &&
        SeriesEquals(a.History, b.History) && a.DailyPeaks.SequenceEqual(b.DailyPeaks);

    public static bool ProviderDisplayEquals(DashboardProvider? a, DashboardProvider? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { StaleAge = b.StaleAge, Windows = b.Windows, Cost = b.Cost, GeminiApi = b.GeminiApi } == b &&
        SequenceEquals(a.Windows, b.Windows, WindowEquals) &&
        CostContentEquals(a.Cost, b.Cost) &&
        GeminiApiEquals(a.GeminiApi, b.GeminiApi);

    public static bool ProviderEqualsIgnoringLoadingAndTime(DashboardProvider? a, DashboardProvider? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { IsLoading = b.IsLoading, StaleAge = b.StaleAge, Windows = b.Windows, Cost = b.Cost, GeminiApi = b.GeminiApi } == b &&
        SequenceEquals(a.Windows, b.Windows, WindowStaticEquals) &&
        CostContentEquals(a.Cost, b.Cost) &&
        GeminiApiEquals(a.GeminiApi, b.GeminiApi);

    public static bool CostDataEquals(CostData? a, CostData? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { Daily = b.Daily } == b &&
        SequenceEquals(a.Daily, b.Daily, DailyEquals);

    public static bool StatusDisplayEquals(ProviderStatus? a, ProviderStatus? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { UpdatedAt = b.UpdatedAt } == b;

    public static bool ApiCreditsDisplayEquals(ApiCreditsInfo? a, ApiCreditsInfo? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { FetchedAtUtc = b.FetchedAtUtc, Contributors = b.Contributors } == b &&
        a.Contributors.SequenceEqual(b.Contributors);

    public static bool WindowPanelStaticEquals(DashboardWindow? a, DashboardWindow? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with { ElapsedPercent = b.ElapsedPercent, ResetText = b.ResetText, Pace = b.Pace, PaceSummary = b.PaceSummary, History = b.History, DailyPeaks = b.DailyPeaks } == b;

    public static bool ProviderPanelStaticEquals(DashboardProvider? a, DashboardProvider? b) =>
        ReferenceEquals(a, b) || a != null && b != null &&
        a with
        {
            IsLoading = b.IsLoading,
            IsStale = b.IsStale,
            StaleAge = b.StaleAge,
            FetchedAtUtc = b.FetchedAtUtc,
            LastSuccessfulFetchUtc = b.LastSuccessfulFetchUtc,
            LastSuccessfulUsageFetchUtc = b.LastSuccessfulUsageFetchUtc,
            LastSuccessfulStatusFetchUtc = b.LastSuccessfulStatusFetchUtc,
            HistorySampleCount = b.HistorySampleCount,
            HistoryOldestUtc = b.HistoryOldestUtc,
            ServiceStatus = b.ServiceStatus,
            ApiCredits = b.ApiCredits,
            Windows = b.Windows,
            Cost = b.Cost,
            GeminiApi = b.GeminiApi
        } == b &&
        StatusDisplayEquals(a.ServiceStatus, b.ServiceStatus) &&
        ApiCreditsDisplayEquals(a.ApiCredits, b.ApiCredits) &&
        SequenceEquals(a.Windows, b.Windows, WindowPanelStaticEquals) &&
        CostContentEquals(a.Cost, b.Cost) &&
        GeminiApiEquals(a.GeminiApi, b.GeminiApi);
}
