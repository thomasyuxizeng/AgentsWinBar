using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>The highest use a window reached on one local day; null when the app saw no reading that day.</summary>
public readonly record struct DailyPeak(DateOnly Date, double? Percent);

/// <summary>
/// A window's highest use day by day, from the stored samples: it shows how often a limit is really reached, which one
/// window's own chart cannot. Samples are kept for 14 days, so a longer period shows those.
/// </summary>
public static class DailyPeakBuilder
{
    public const int MaxDays = 14;
    public const int MinDays = 7;

    /// <summary>The days charted for a cost period: never less than a week, never more than is kept.</summary>
    public static int Days(int rangeDays) => Math.Clamp(rangeDays, MinDays, MaxDays);

    public static IReadOnlyList<DailyPeak> Build(IEnumerable<UsageHistorySample> samples, DateOnly today, int days, TimeZoneInfo zone)
    {
        var peaks = new double?[days];
        var first = today.AddDays(1 - days);
        foreach (var sample in samples)
        {
            if (!double.IsFinite(sample.UsedPercent) || sample.UsedPercent < 0) continue;
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(sample.Timestamp), zone)).DayNumber - first.DayNumber;
            if (day < 0 || day >= days) continue;
            if (peaks[day] is not { } peak || sample.UsedPercent > peak) peaks[day] = sample.UsedPercent;
        }
        return peaks.Select((peak, i) => new DailyPeak(first.AddDays(i), peak)).ToArray();
    }

    /// <summary>The chart's caption: "≥90% on 3/14 days", "Max 62%" or "No readings".</summary>
    public static string Short(IReadOnlyList<DailyPeak> peaks)
    {
        var known = peaks.Where(p => p.Percent.HasValue).ToList();
        if (known.Count == 0) return "No readings";
        var near = known.Count(p => p.Percent >= UsageThresholds.Critical);
        return near > 0 ? $"≥{UsageThresholds.Critical:0}% on {near}/{known.Count} days" : $"Max {Math.Floor(known.Max(p => p.Percent!.Value)):0}%";
    }

    /// <summary>"Reached 90% on 3 of 14 days", "Highest 62% in 7 days", or that nothing was recorded.</summary>
    public static string Summary(IReadOnlyList<DailyPeak> peaks)
    {
        var known = peaks.Where(p => p.Percent.HasValue).ToList();
        if (known.Count == 0) return "No readings in these days yet";
        var near = known.Count(p => p.Percent >= UsageThresholds.Critical);
        var days = known.Count == 1 ? "1 day" : $"{known.Count} days";
        return near > 0 ? $"Reached {UsageThresholds.Critical:0}% on {near} of {days}" : $"Highest {Math.Floor(known.Max(p => p.Percent!.Value)):0}% in {days}";
    }
}
