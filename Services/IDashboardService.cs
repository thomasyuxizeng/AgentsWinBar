using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Services;

public interface IDashboardService
{
    DashboardSnapshot GetSnapshot(IReadOnlyList<UsageData> providers, DateTime? lastRefreshUtc,
        DateTime? nextRefreshUtc = null, TimeSpan? effectiveRefreshInterval = null, RefreshCadence? refreshCadence = null);
    /// <summary>Frees the history kept between snapshots, once no dashboard is open to ask for the next one.</summary>
    void ReleaseHistory();
    Task RefreshDiagnosticsAsync(CancellationToken ct = default);
    Task RefreshApiCreditsAsync(bool force, CancellationToken ct = default);
    /// <summary>The last reading of every DeepSeek route; null before the first one and in developer mode.</summary>
    DeepSeekUsage? DeepSeek { get; }
    /// <summary>Reads the DeepSeek routes' records on this PC. Its own call, so it never waits for the billing services.</summary>
    Task RefreshDeepSeekAsync(CancellationToken ct = default);
}
