using System.Globalization;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>The one state a usage window's row marks, by urgency; <see cref="Heading"/> is a plain number, the others are chips.</summary>
public enum PaceMark { None, Heading, ResetEarly, RunsOut, AtLimit }

/// <summary>
/// One usage window as a row of short values, the same on every screen: name, pace, time to the reset and percent used.
/// <paramref name="Tip"/> has the same facts in full, one labelled fact a line, for the tooltip and screen readers.
/// </summary>
/// <param name="Reset">"2d 3h", "now", or the provider's own words when it gives no time; empty when unknown.</param>
/// <param name="Pace">"→ 96%" (use at the reset at this pace), "Out in 5m", "At limit", "Reset early", or empty.</param>
/// <param name="HeadingPercent">Where the bar will be at the reset at this pace; -1 when unknown or past the limit.</param>
public sealed record WindowLine(string Title, string Percent, string Reset, PaceMark Mark, string Pace, double HeadingPercent, string Tip)
{
    public static readonly WindowLine Empty = new(string.Empty, string.Empty, string.Empty, PaceMark.None, string.Empty, -1, string.Empty);

    /// <param name="earlyDetail">"Reset early 2h ago · 79% to 3%" for a window that was reset ahead of schedule, else empty.</param>
    /// <param name="countdown">False leaves the time still to go out of the tip, so a display that compares tips is not redrawn every minute.</param>
    public static WindowLine For(string title, UsageWindow window, DateTime nowUtc, string earlyDetail = "", bool countdown = true) =>
        Build(title, window.Percent, window.WindowMinutes, window.ResetAt, window.ResetIn,
            PaceCalculator.Project(window.Percent, window.WindowMinutes, window.ResetAt, nowUtc), nowUtc, earlyDetail, null, countdown);

    public static WindowLine For(DashboardWindow window, DateTime nowUtc) =>
        Build(window.Title, window.UsedPercent, window.WindowMinutes, window.ResetsAtUtc, window.ResetText, window.Pace, nowUtc,
            EarlyResetDisplay.Detail(window.EarlyResetAtUtc, window.EarlyResetFromPercent, window.EarlyResetToPercent, nowUtc), window.LastChangedAtUtc, true);

    private static WindowLine Build(string title, double usedPercent, int minutes, DateTime? resetsAt, string? resetWords, PaceProjection pace,
        DateTime nowUtc, string earlyDetail, DateTime? movedAt, bool countdown)
    {
        var used = double.IsFinite(usedPercent) ? Math.Max(0, usedPercent) : 0;
        var percent = $"{used:F0}%";
        var reset = ResetIn(resetsAt, nowUtc) ?? WithoutVerb(resetWords);
        var mark = UsageThresholds.IsAtLimit(used) ? PaceMark.AtLimit
            : pace.Kind == PaceKind.WillRunOut ? PaceMark.RunsOut
            : earlyDetail.Length > 0 ? PaceMark.ResetEarly
            : pace.Kind == PaceKind.OnTrack ? PaceMark.Heading : PaceMark.None;
        var text = mark switch
        {
            PaceMark.AtLimit => "At limit",
            PaceMark.RunsOut => $"Out in {PaceCalculator.FormatDuration(pace.MinutesToLimit)}",
            PaceMark.ResetEarly => "Reset early",
            PaceMark.Heading => $"→ {Math.Round(pace.ProjectedUsedAtReset):F0}%",
            _ => string.Empty
        };

        var level = UsageThresholds.Label(used);
        var summary = PaceCalculator.Summarize(pace);
        var elapsed = ResetTimeFormatter.ElapsedPercent(resetsAt, minutes, nowUtc);
        var lines = new List<string?>
        {
            $"{title}: {percent} used" + (level.Length > 0 ? $", {level.ToLowerInvariant()}" : string.Empty),
            resetsAt is { } at ? $"Resets: {(countdown ? $"{(reset == "now" ? reset : "in " + reset)} · " : string.Empty)}{When(at, TimeZoneInfo.Local)}"
                : reset.Length > 0 ? $"Resets: {reset}" : null,
            summary.Length > 0 && mark != PaceMark.AtLimit ? $"Pace: {summary}" : null,
            minutes <= 0 ? null : elapsed is { } gone ? $"Time: {gone:F0}% of {Length(minutes)} gone" : $"Window: {Length(minutes)}",
            movedAt is { } moved ? $"Last change: {StaleCaption.Age(moved, nowUtc)}" : null,
            earlyDetail
        };
        return new WindowLine(title, percent, reset, mark, text, pace.Kind == PaceKind.OnTrack ? pace.ProjectedUsedAtReset : -1,
            string.Join('\n', lines.Where(l => !string.IsNullOrEmpty(l))));
    }

    /// <summary>"2d 3h", "now" once it is due, null when the time is unknown.</summary>
    public static string? ResetIn(DateTime? resetsAt, DateTime nowUtc) => resetsAt is not { } at ? null
        : DashboardValues.Utc(at) - DashboardValues.Utc(nowUtc) is var left && left <= TimeSpan.Zero ? "now" : PaceCalculator.FormatDuration(left.TotalMinutes);

    /// <summary>"Sun 27 Dec, 5:22 AM" in <paramref name="zone"/>.</summary>
    public static string When(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(utc), zone).ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture);

    /// <summary>"5h", "7d", "90m": the length of a window.</summary>
    public static string Length(int minutes) => minutes % 1440 == 0 ? $"{minutes / 1440}d"
        : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes}m";

    // "resets Oct 2, 1pm" and "Resets in 2h" sit under a heading or a mark that already says "resets"
    private static string WithoutVerb(string? words)
    {
        var text = words?.Trim() ?? string.Empty;
        foreach (var verb in new[] { "resets in ", "resets " })
            if (text.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) return text[verb.Length..].Trim();
        return text;
    }
}
