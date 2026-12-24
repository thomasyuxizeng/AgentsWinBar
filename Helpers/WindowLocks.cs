using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// Which short windows are locked: a 5-hour window has nothing to give while the weekly limit it counts towards is used up, whatever its own
/// number says. The account's session goes with its week, and a titled pool's "5-hour" with the same pool's "weekly".
/// </summary>
public static class WindowLocks
{
    /// <summary>The lock on the account's session window, or null when it can be used (or its own reset is the later one).</summary>
    public static WindowLock? Session(UsageData data, DateTime nowUtc) =>
        data.Session is { } session && data.Weekly is { } weekly ? For(Facts(session), Facts(weekly), nowUtc, UsageStaleness.OldReadingUtc(data)) : null;

    /// <summary>The lock on one of the account's titled windows; null for any that is not the 5-hour window of a pool with a weekly one.</summary>
    public static WindowLock? Extra(UsageData data, ExtraUsageWindow window, DateTime nowUtc) =>
        PoolWeek(window.Title, data.ExtraWindows, w => w.Title) is { } weekly
            ? For(Facts(window.Window), Facts(weekly.Window), nowUtc, UsageStaleness.OldReadingUtc(data)) : null;

    /// <summary>The same windows with their locks set.</summary>
    public static IReadOnlyList<DashboardWindow> Apply(IReadOnlyList<DashboardWindow> windows, DateTime nowUtc, DateTime? oldReadingUtc) =>
        windows.Select(window =>
        {
            var weekly = window.Kind switch
            {
                DashboardWindowKind.Session => windows.FirstOrDefault(w => w.Kind == DashboardWindowKind.Weekly),
                DashboardWindowKind.Extra => PoolWeek(window.Title, windows.Where(w => w.Kind == DashboardWindowKind.Extra), w => w.Title),
                _ => null
            };
            return weekly != null && For(Facts(window), Facts(weekly), nowUtc, oldReadingUtc) is { } locked ? window with { Lock = locked } : window;
        }).ToList();

    private readonly record struct Window(double Used, int Minutes, DateTime? ResetsAt);
    private static Window Facts(UsageWindow w) => new(w.Percent, w.WindowMinutes, w.ResetAt);
    private static Window Facts(DashboardWindow w) => new(w.UsedPercent, w.WindowMinutes, w.ResetsAtUtc);

    private static WindowLock? For(Window window, Window weekly, DateTime nowUtc, DateTime? oldReadingUtc)
    {
        if (!UsageThresholds.IsAtLimit(weekly.Used) || weekly.Minutes > 0 && window.Minutes >= weekly.Minutes) return null;
        if (WindowLine.IsFromBeforeReset(weekly.ResetsAt, weekly.Minutes, nowUtc, oldReadingUtc)) return null;
        DateTime? until = weekly.ResetsAt is { } at ? DashboardValues.Utc(at) : null;
        if (until <= DashboardValues.Utc(nowUtc)) return null;
        // Used up itself and back later than the week: its own reset is the one to wait for
        if (UsageThresholds.IsAtLimit(window.Used) && window.ResetsAt is { } own && DashboardValues.Utc(own) >= until) return null;
        return new WindowLock { UntilUtc = until };
    }

    private const string FiveHour = " " + WindowTitles.FiveHour;

    private static T? PoolWeek<T>(string title, IEnumerable<T> windows, Func<T, string> titleOf) where T : class =>
        !title.EndsWith(FiveHour, StringComparison.OrdinalIgnoreCase) ? null
            : windows.FirstOrDefault(w => string.Equals(titleOf(w), $"{title[..^FiveHour.Length]} {WindowTitles.Weekly}", StringComparison.OrdinalIgnoreCase));
}
