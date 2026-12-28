using System.Globalization;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// Where a usage window is heading: no forecast, a percentage at the reset, out before it, already at the limit, or locked because the weekly
/// limit is used up.
/// </summary>
public enum PaceMark { None, Forecast, RunsOut, AtLimit, Locked }

/// <summary>
/// One usage window as a row of short values, the same on every screen: name, percent used, where it will be at the reset and the time
/// to it. A value nobody knows is <see cref="NoValue"/>, never a blank. <paramref name="Tip"/> has the same facts in full, one labelled
/// fact a line, for the tooltip and screen readers.
/// </summary>
/// <param name="Reset">"2d 3h", "now", or the provider's own words when it gives no time. The weekly reset's time for a locked window.</param>
/// <param name="AtReset">"96%" (use at the reset at this pace), "Out in 5m", "At limit" or "Locked".</param>
/// <param name="UsedPercent">What the bar fills; 0 when the reading is from before the last reset.</param>
/// <param name="ForecastPercent">Where the bar will be at the reset at this pace: 100 when it runs out first, -1 without a forecast.</param>
/// <param name="Elapsed">"64%": how much of the window's time has passed.</param>
/// <param name="Accent">The bar's own colour, for a window that keeps one.</param>
/// <param name="ResetEarly">The window was reset ahead of schedule in the last day.</param>
/// <param name="TimePercent">How much of the window's time has passed, for the bar's time layer; -1 when unknown.</param>
public sealed record WindowLine(string Title, string Percent, string Reset, PaceMark Mark, string AtReset, double UsedPercent, double ForecastPercent,
    string Elapsed, bool ResetEarly, string Tip, WindowAccent Accent = WindowAccent.None, double TimePercent = -1)
{
    /// <summary>The bar's own tooltip: the facts of <see cref="Tip"/>, with the forecast under the name of the bar's marker.</summary>
    public string BarTip { get; init; } = Tip;

    /// <summary>When the limit comes, as a share of the window's time, for one that runs out before its reset; -1 otherwise. From there to 100 is the time locked out.</summary>
    public double LimitPercent { get; init; } = -1;

    /// <summary>How strongly <see cref="AtReset"/> is shown.</summary>
    public StateEmphasis Emphasis { get; init; }

    /// <summary>What the percentage is of, beside the name where there is room ("$42.10 of $100.00"); empty for a usage window.</summary>
    public string Note { get; init; } = string.Empty;

    /// <summary>False when the allowance is not known: there is nothing to measure against, so no bar.</summary>
    public bool HasMeter { get; init; } = true;

    public const string NoValue = "—";

    public static readonly WindowLine Empty = new(string.Empty, string.Empty, string.Empty, PaceMark.None, string.Empty, 0, -1, string.Empty, false, string.Empty);

    /// <summary>The limit comes before the reset at this pace.</summary>
    public bool RunsOut => Mark == PaceMark.RunsOut;

    /// <param name="earlyDetail">"Reset early 2h ago · 79% to 3%" for a window that was reset ahead of schedule, else empty.</param>
    /// <param name="countdown">False leaves the time still to go out of the tip, so a display that compares tips is not redrawn every minute.</param>
    /// <param name="oldReadingUtc">When the numbers were read, for a reading that could not be refreshed since; null while it is fresh.</param>
    /// <param name="locked">Set when the weekly limit is used up (<see cref="WindowLocks"/>).</param>
    public static WindowLine For(string title, UsageWindow window, DateTime nowUtc, string earlyDetail = "", bool countdown = true, DateTime? oldReadingUtc = null,
        WindowLock? locked = null) =>
        Build(title, window.Percent, window.WindowMinutes, window.ResetAt, window.ResetIn,
            window.NoMeter ? new PaceProjection(PaceKind.Unknown) : PaceCalculator.Project(window.Percent, window.WindowMinutes, window.ResetAt, nowUtc),
            nowUtc, earlyDetail, null, countdown, oldReadingUtc, locked, !window.NoMeter, window.Detail)
            with { Accent = WindowAccents.FromTitle(title), Note = window is { NoMeter: true, Counted: { } counted } ? $"{counted.RequestsText} requests" : string.Empty };

    public static WindowLine For(DashboardWindow window, DateTime nowUtc, DateTime? oldReadingUtc = null) =>
        Build(window.Title, window.UsedPercent, window.WindowMinutes, window.ResetsAtUtc, window.ResetText, window.Pace, nowUtc,
            EarlyResetDisplay.Detail(window.EarlyResetAtUtc, window.EarlyResetFromPercent, window.EarlyResetToPercent, nowUtc), window.LastChangedAtUtc, true, oldReadingUtc, window.Lock,
            window.UsedPercentKnown, window.Detail) with { Accent = window.Accent };

    /// <summary>The Claude API credits as a window that runs over the billing cycle (whole UTC days), so their forecast is made and drawn like any other.</summary>
    public static WindowLine For(ApiCreditsInfo credits, DateTime nowUtc) => For("API credits", new UsageWindow
    {
        ReportedPercent = credits.PercentUsed,
        WindowMinutes = Math.Max(0, credits.CycleEnd.DayNumber - credits.CycleStart.DayNumber) * 1440,
        ResetAt = DateTime.SpecifyKind(credits.CycleEnd.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)
    }, nowUtc, oldReadingUtc: credits.IsStale ? credits.FetchedAtUtc ?? nowUtc : null) with { Accent = WindowAccent.None };

    /// <summary>
    /// A monthly limit as a row like the windows'. Without a forecast: how long its month has run is not known. Null when it has reset since it was
    /// read, as nothing is known of the new month.
    /// </summary>
    public static WindowLine? For(SpendLimit? limit, DateTime nowUtc, DateTime? oldReadingUtc = null)
    {
        if (limit == null || limit.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) <= DashboardValues.Utc(nowUtc)) return null;
        var title = limit.Kind == SpendLimitKind.MonthlyCredits ? "Monthly credits" : "Monthly spend";
        var line = For(title, new UsageWindow { ReportedPercent = limit.UsedPercent, ResetAt = limit.ResetsAtUtc }, nowUtc, oldReadingUtc: oldReadingUtc) with { Accent = WindowAccent.None };
        if (limit is not { Used: { } used, Limit: { } most }) return line;
        string Amount(decimal value) => limit.Currency is { } currency ? CostFormatter.Money(value, currency) : value.ToString("#,0.##", CultureInfo.InvariantCulture);
        var note = $"{Amount(used)} of {Amount(most)}";
        var first = line.Tip.IndexOf('\n');
        var tip = line.Tip.Insert(first < 0 ? line.Tip.Length : first, $", {note}{(limit.Currency == null ? " credits" : string.Empty)}");
        return line with { Note = note, Tip = tip, BarTip = tip };
    }

    private static WindowLine Build(string title, double usedPercent, int minutes, DateTime? resetsAt, string? resetWords, PaceProjection pace,
        DateTime nowUtc, string earlyDetail, DateTime? movedAt, bool countdown, DateTime? oldReadingUtc, WindowLock? locked, bool metered = true, string detail = "")
    {
        var used = double.IsFinite(usedPercent) ? Math.Max(0, usedPercent) : 0;
        var percent = metered ? $"{used:F0}%" : NoValue;
        // Of a window that is not measured only its reset matters
        if (!metered) minutes = 0;
        var read = oldReadingUtc is { } readAt ? $"Read: {StaleCaption.Age(readAt, nowUtc)}" : null;
        var beforeReset = IsFromBeforeReset(resetsAt, minutes, nowUtc, oldReadingUtc);
        if (beforeReset && locked == null)
            return new WindowLine(title, NoValue, NoValue, PaceMark.None, NoValue, 0, -1, NoValue, false,
                $"{title}: reset since the last reading\nBefore that: {percent} used\n{read}");

        // The time to wait for is the weekly reset, and the window's own pace and clock no longer matter
        if (locked != null) (resetsAt, resetWords, minutes) = (locked.UntilUtc, null, 0);
        if (beforeReset) (used, percent) = (0, NoValue);

        // An old reading says nothing about the pace since: no forecast is made from it
        var forecast = oldReadingUtc == null && locked == null ? pace : new PaceProjection(PaceKind.Unknown);
        var mark = locked != null ? PaceMark.Locked
            : UsageThresholds.IsAtLimit(used) ? PaceMark.AtLimit
            : forecast.Kind == PaceKind.WillRunOut ? PaceMark.RunsOut
            : forecast.Kind == PaceKind.OnTrack ? PaceMark.Forecast : PaceMark.None;
        var atReset = mark switch
        {
            PaceMark.Locked => "Locked",
            PaceMark.AtLimit => "At limit",
            PaceMark.RunsOut => $"Out in {PaceCalculator.FormatShort(forecast.MinutesToLimit)}",
            PaceMark.Forecast => $"{Math.Round(forecast.ProjectedUsedAtReset):F0}%",
            _ => NoValue
        };

        var words = WithoutVerb(resetWords);
        var reset = ResetIn(resetsAt, nowUtc) ?? words;
        var summary = PaceCalculator.Brief(forecast);
        var elapsed = ResetTimeFormatter.ElapsedPercent(resetsAt, minutes, nowUtc);
        var paceLine = summary.Length > 0 && mark != PaceMark.AtLimit ? $"At this pace: {summary}" : null;
        var markerLine = mark switch
        {
            PaceMark.Forecast => $"Forecast at reset: {atReset}",
            PaceMark.RunsOut => $"Out in {PaceCalculator.FormatDuration(forecast.MinutesToLimit)}: locked out for the last {PaceCalculator.FormatDuration(forecast.MinutesBeforeReset)}",
            _ => paceLine
        };
        string Tip(string? paceOrMarker) => string.Join('\n', new[]
        {
            !metered && !beforeReset ? $"{title}: {(mark switch { PaceMark.AtLimit => "at limit", PaceMark.Locked => "locked (weekly limit used up)", _ => "size of the limit not known" })}"
                : $"{title}: {(beforeReset ? "reset since the last reading" : percent + " used")}{(mark switch { PaceMark.AtLimit => ", at limit", PaceMark.Locked => ", locked (weekly limit used up)", _ => string.Empty })}",
            resetsAt is { } at ? $"{(locked != null ? "Unlocks" : "Resets")}: {(countdown ? $"{(reset == "now" ? reset : "in " + reset)} · " : string.Empty)}{When(at, TimeZoneInfo.Local)}"
                : reset.Length > 0 ? $"Resets: {reset}" : null,
            paceOrMarker,
            minutes <= 0 ? null : elapsed is { } gone ? $"Time: {gone:F0}% of {Length(minutes)} gone" : $"Window: {Length(minutes)}",
            movedAt is { } moved ? $"Last change: {StaleCaption.Age(moved, nowUtc)}" : null,
            detail,
            read,
            earlyDetail
        }.Where(l => !string.IsNullOrEmpty(l)));
        var shortReset = resetsAt is { } then ? ResetIn(then, nowUtc, PaceCalculator.FormatShort)! : words;
        return new WindowLine(title, percent, shortReset.Length > 0 ? shortReset : NoValue, mark, atReset, used,
            mark switch { PaceMark.RunsOut => 100, PaceMark.Forecast => Math.Round(forecast.ProjectedUsedAtReset), _ => -1 },
            elapsed is { } share ? $"{share:F0}%" : NoValue, earlyDetail.Length > 0,
            Tip(paceLine), TimePercent: elapsed is { } passed ? Math.Round(passed, 1) : -1) { BarTip = Tip(markerLine), HasMeter = metered, Emphasis = ChipRule.For(mark, forecast.MinutesToLimit),
            LimitPercent = mark == PaceMark.RunsOut ? Math.Round(100 - forecast.MinutesBeforeReset / minutes * 100, 1) : -1 };
    }

    /// <summary>
    /// An old reading from before the window's last reset: its reset time has passed, or the window it names only began after the reading.
    /// </summary>
    public static bool IsFromBeforeReset(DateTime? resetsAt, int minutes, DateTime nowUtc, DateTime? oldReadingUtc)
    {
        if (oldReadingUtc is not { } read || resetsAt is not { } at) return false;
        var reset = DashboardValues.Utc(at);
        return reset <= DashboardValues.Utc(nowUtc) ||
            minutes > 0 && reset.AddMinutes(-minutes) > DashboardValues.Utc(read) + BurndownBuilder.ResetTolerance;
    }

    /// <summary>"2d 3h", "now" once it is due, null when the time is unknown.</summary>
    public static string? ResetIn(DateTime? resetsAt, DateTime nowUtc) => ResetIn(resetsAt, nowUtc, PaceCalculator.FormatDuration);

    private static string? ResetIn(DateTime? resetsAt, DateTime nowUtc, Func<double, string> format) => resetsAt is not { } at ? null
        : DashboardValues.Utc(at) - DashboardValues.Utc(nowUtc) is var left && left <= TimeSpan.Zero ? "now" : format(left.TotalMinutes);

    /// <summary>"Sun 27 Dec, 5:22 AM" in <paramref name="zone"/>.</summary>
    public static string When(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(utc), zone).ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture);

    /// <summary>"5h", "7d", "90m": the length of a window.</summary>
    public static string Length(int minutes) => minutes % 1440 == 0 ? $"{minutes / 1440}d"
        : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes}m";

    // "resets Oct 2, 1pm" and "Resets in 2h" sit under a heading that already says "resets"
    private static string WithoutVerb(string? words)
    {
        var text = words?.Trim() ?? string.Empty;
        foreach (var verb in new[] { "resets in ", "resets " })
            if (text.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) return text[verb.Length..].Trim();
        return text;
    }
}
