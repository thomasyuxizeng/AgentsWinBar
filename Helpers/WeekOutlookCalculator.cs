using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// What an account's own usage samples say about its week. <paramref name="FullSessionsLeft"/>: how many full session
/// windows the rest of the week is worth at the owner's usual mix of models (null without enough samples).
/// <paramref name="SessionsFitReset"/>: that is at least as many as can run back to back before the weekly reset.
/// <paramref name="LastWeekUsedPercent"/>: how much of the previous weekly window was used when it reset.
/// </summary>
public sealed record WeekOutlook(double? FullSessionsLeft, bool SessionsFitReset, double? LastWeekUsedPercent);

/// <summary>
/// Reads the week's outlook from the stored samples (the last 14 days). One full session costs a share of the weekly
/// allowance that no provider states, but the samples show it: the points the weekly window gained while the session window
/// gained its points. Only spans the app watched count, so a night with the app closed does not distort the rate.
/// </summary>
public static class WeekOutlookCalculator
{
    /// <summary>Samples further apart than this are not compared: what happened in between was not seen.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(45);
    /// <summary>At least one and a half sessions' worth of use, and enough weekly movement to be more than rounding.</summary>
    private const double MinSessionPoints = 150;
    private const double MinWeeklyPoints = 3;
    /// <summary>The previous week's last sample must be this close to its reset to stand for the whole week.</summary>
    private static readonly TimeSpan LastWeekTail = TimeSpan.FromHours(12);

    public static WeekOutlook? Build(IReadOnlyList<UsageHistorySample> samples, UsageWindow? session, UsageWindow? weekly, DateTime nowUtc)
    {
        if (weekly == null || samples == null || samples.Count == 0 || !double.IsFinite(weekly.Percent)) return null;
        var now = DashboardValues.Utc(nowUtc);
        double sessionPoints = 0, weeklyPoints = 0;
        UsageHistorySample? lastSession = null, lastWeekly = null;
        DateTime? previousReset = null;
        double previousUsed = 0;
        var previousSeen = DateTime.MinValue;
        var currentReset = weekly.ResetAt is { } r ? DashboardValues.Utc(r) : (DateTime?)null;

        foreach (var sample in InOrder(samples))
        {
            if (!double.IsFinite(sample.UsedPercent)) continue;
            if (sample.WindowKey == "session")
            {
                sessionPoints += Gain(lastSession, sample);
                lastSession = sample;
            }
            else if (sample.WindowKey == "weekly")
            {
                weeklyPoints += Gain(lastWeekly, sample);
                lastWeekly = sample;
                if (sample.ResetsAt is not { } resetsAt) continue;
                var reset = DashboardValues.Utc(resetsAt);
                if (reset > now || now - reset > TimeSpan.FromDays(9) || currentReset is { } current && current - reset < TimeSpan.FromDays(1)) continue;
                if (previousReset == null || reset - previousReset.Value > BurndownBuilder.ResetTolerance)
                {
                    previousReset = reset;
                    previousUsed = 0;
                }
                previousUsed = Math.Max(previousUsed, sample.UsedPercent);
                previousSeen = DashboardValues.Utc(sample.Timestamp);
            }
        }

        double? sessionsLeft = null;
        var fits = false;
        if (session != null && sessionPoints >= MinSessionPoints && weeklyPoints >= MinWeeklyPoints)
        {
            var left = Math.Max(0, 100 - weekly.Percent) / (weeklyPoints / sessionPoints * 100);
            sessionsLeft = left >= 10 ? Math.Floor(left) : Math.Floor(left * 2) / 2;
            fits = session.WindowMinutes > 0 && currentReset is { } reset && reset > now &&
                left >= (reset - now).TotalMinutes / session.WindowMinutes;
        }
        double? lastWeek = previousReset is { } ended && ended - previousSeen <= LastWeekTail ? Math.Min(100, Math.Round(previousUsed)) : null;
        return sessionsLeft == null && lastWeek == null ? null : new WeekOutlook(sessionsLeft, fits, lastWeek);
    }

    /// <summary>"2.5", "9", "10+" from ten, "0" when less than half a session is left or the week is used up; empty when unknown.</summary>
    public static string SessionsLeft(WeekOutlook? outlook, double weeklyUsedPercent) => outlook?.FullSessionsLeft is not { } sessions ? string.Empty
        : sessions < 0.5 || UsageThresholds.IsAtLimit(weeklyUsedPercent) ? "0"
        : sessions >= 10 ? "10+" : sessions.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// "About 2 full sessions left this week · last week 94% used". Empty when there is nothing to say; a week with
    /// more room than time says so instead of a session count nobody could use.
    /// </summary>
    public static string Text(WeekOutlook? outlook)
    {
        if (outlook == null) return string.Empty;
        var parts = new List<string>(2);
        if (outlook.FullSessionsLeft is { } sessions)
        {
            parts.Add(outlook.SessionsFitReset ? "Enough for nonstop sessions this week"
                : sessions < 0.5 ? "Less than half a full session left this week"
                : sessions <= 1 ? $"About {(sessions < 1 ? "half a" : "1")} full session left this week"
                : $"About {sessions.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} full sessions left this week");
        }
        if (outlook.LastWeekUsedPercent is { } last) parts.Add($"{(parts.Count > 0 ? "last" : "Last")} week {last:0}% used");
        return string.Join(" · ", parts);
    }

    /// <summary>Points used between two samples: the climb inside one window, or a new window's use so far.</summary>
    private static double Gain(UsageHistorySample? from, UsageHistorySample to)
    {
        if (from == null || DashboardValues.Utc(to.Timestamp) - DashboardValues.Utc(from.Timestamp) > MaxGap) return 0;
        return SameWindow(from.ResetsAt, to.ResetsAt) ? Math.Max(0, to.UsedPercent - from.UsedPercent) : Math.Max(0, to.UsedPercent);
    }

    private static bool SameWindow(DateTime? a, DateTime? b) => a is { } x && b is { } y
        ? (DashboardValues.Utc(x) - DashboardValues.Utc(y)).Duration() <= BurndownBuilder.ResetTolerance : a == null && b == null;

    private static IEnumerable<UsageHistorySample> InOrder(IReadOnlyList<UsageHistorySample> samples)
    {
        for (var i = 1; i < samples.Count; i++)
        {
            if (samples[i].Timestamp < samples[i - 1].Timestamp) return samples.OrderBy(s => DashboardValues.Utc(s.Timestamp));
        }
        return samples;
    }
}
