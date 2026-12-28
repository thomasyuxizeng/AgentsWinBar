using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>The DeepSeek routes as readings for the taskbar strip and the overlay, which draw them like any provider's.</summary>
public static class DeepSeekMini
{
    /// <summary>The logo and name of these readings. Not a provider the app signs in to or refreshes (<see cref="ProviderConstants"/>).</summary>
    public const string Id = "deepseek";

    /// <summary>A route with one window, once it is read: the mini displays leave the second bar out.</summary>
    public static bool HasOneBar(UsageData data) => data is { Provider: Id, IsLoading: false, ExtraWindows.Count: < 2 };

    /// <summary>One reading per route, with a bar for each window whose allowance is known; loading until the first <paramref name="usage"/>.</summary>
    public static IReadOnlyList<UsageData> Readings(DeepSeekUsage? usage, IReadOnlyList<DeepSeekRoute> routes, DateTimeOffset now) =>
        routes.Select(route =>
        {
            var name = DeepSeekLine.RouteName(route);
            var meter = usage?.Routes.FirstOrDefault(r => r.Route == route);
            var windows = meter?.Windows.Where(w => w.Estimate != null && !(w.ResetUtc <= now)).ToList() ?? [];
            return new UsageData
            {
                Provider = Id, AccountLabel = name,
                // Two of the same logo need telling apart
                AccountMark = routes.Count > 1 ? name[..1].ToUpperInvariant() : string.Empty,
                IsLoading = usage == null,
                FetchedAt = usage?.AsOfUtc.UtcDateTime ?? now.UtcDateTime,
                UsageFetchOutcome = windows.Count > 0 ? FetchOutcome.Success : FetchOutcome.Unavailable,
                ExtraWindows = windows.Select(w => new ExtraUsageWindow
                {
                    Key = w.Kind.ToString(), Title = DeepSeekLine.WindowName(w) + WindowTitles.Estimated,
                    Window = new UsageWindow
                    {
                        ReportedPercent = DeepSeekLine.AtLimit(meter!, now) ? 100 : Math.Min(100, (double)w.Estimate!.Percent),
                        ResetAt = w.ResetUtc?.UtcDateTime,
                        WindowMinutes = w is { StartUtc: { } start, ResetUtc: { } end } ? (int)Math.Round((end - start).TotalMinutes) : 0
                    }
                }).ToList()
            };
        }).ToList();
}
