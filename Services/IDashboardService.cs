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
}
