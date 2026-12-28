using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>What a flyout card says when there are no numbers to draw, and the one line a screen reader gets for the whole card.</summary>
public static class CardNarration
{
    /// <summary>
    /// The account's state for the card's corner: "Signed out", the age of numbers that could not be refreshed ("19h old"), or "Refresh failed"
    /// without any. Null while all is well.
    /// </summary>
    public static StateLabel? State(UsageData data, DateTime nowUtc) =>
        UsageStaleness.IsSignedOut(data) ? new(StateEmphasis.Critical, "Signed out")
        : UsageStaleness.OldReadingUtc(data) is { } read ? new(StateEmphasis.Caution, StaleCaption.Old(read, nowUtc))
        : data.HasError && !HasNumbers(data) ? new(StateEmphasis.Critical, "Refresh failed") : null;

    /// <summary>What <see cref="State"/> leaves out, for the line under it: the age of a signed-out account's numbers, or that a refresh failed.</summary>
    public static StateLabel? StateDetail(UsageData data, DateTime nowUtc) =>
        UsageStaleness.OldReadingUtc(data) is not { } read ? null
        : UsageStaleness.IsSignedOut(data) ? new(StateEmphasis.Caution, StaleCaption.Old(read, nowUtc))
        : data.HasError ? new(StateEmphasis.Critical, "Refresh failed") : null;

    /// <summary>The card's line in place of its bars; empty when <see cref="State"/> already says why there are none.</summary>
    public static string NoNumbers(UsageData data) =>
        UsageStaleness.IsSignedOut(data) ? string.Empty
        : data.HasError ? RefreshFailure.Short(data.Error)
        : data.IsLoading ? "Reading usage…"
        : "No usage yet";

    private static bool HasNumbers(UsageData data) => data.Session != null || data.Weekly != null;

    /// <summary>What went wrong in the provider's or the reader's own words; empty when that is not known.</summary>
    public static string ProblemDetail(UsageData data) =>
        (data.AuthRequired && !string.IsNullOrWhiteSpace(data.AuthMessage) ? data.AuthMessage : data.Error)?.Trim() ?? string.Empty;

    /// <summary>"Claude · Work. 5-hour 62% used, resets in 1h 47m. Weekly 78% used, resets in 2d 3h, runs out in 1d 8h. Stale · last updated 2h ago".</summary>
    public static string Card(string name, UsageData data, DateTime nowUtc)
    {
        var parts = new List<string> { name };
        var oldReading = UsageStaleness.OldReadingUtc(data);
        void Window(string title, UsageWindow? window, WindowLock? locked = null)
        {
            if (window == null) return;
            if (locked != null)
            {
                parts.Add($"{title} locked, weekly limit used up" + (WindowLine.ResetIn(locked.UntilUtc, nowUtc) is { } left ? $", unlocks in {left}" : string.Empty));
                return;
            }
            if (WindowLine.IsFromBeforeReset(window.ResetAt, window.WindowMinutes, nowUtc, oldReading))
            {
                parts.Add($"{title} reset since the last reading");
                return;
            }
            var reset = window.ResetText;
            if (window.NoMeter)
            {
                parts.Add($"{title} {(UsageThresholds.IsAtLimit(window.Percent) ? "at limit" : "limit not known")}" + (reset.Length > 0 ? $", {char.ToLowerInvariant(reset[0])}{reset[1..]}" : string.Empty)
                    + (window.Counted is { } counted ? $", {counted.Text}" : string.Empty));
                return;
            }
            // The card's forecast, in words; an old reading says nothing about the pace since
            var pace = oldReading != null ? new(PaceKind.Unknown) : PaceCalculator.Project(window.Percent, window.WindowMinutes, window.ResetAt, nowUtc);
            parts.Add($"{title} {window.PercentText} used" + (reset.Length > 0 ? $", {char.ToLowerInvariant(reset[0])}{reset[1..]}" : string.Empty)
                + (pace.Kind == PaceKind.WillRunOut ? $", runs out in {PaceCalculator.FormatDuration(pace.MinutesToLimit)}" : string.Empty));
        }
        Window(data.SessionLabel, data.Session, WindowLocks.Session(data, nowUtc));
        Window(data.WeeklyLabel, data.Weekly);
        if (parts.Count > 1)
        {
            foreach (var extra in data.ExtraWindows) Window(extra.Title, extra.Window, WindowLocks.Extra(data, extra, nowUtc));
            if (WindowLine.For(data.SpendLimit, nowUtc, oldReading) is { } limit) parts.Add(limit.Tip.Replace("\n", ", "));
            parts.AddRange(BankedResetLine.For(data.BankedResets, nowUtc, oldReading != null).Select(l => l.Spoken));
        }
        if (parts.Count == 1)
        {
            if (State(data, nowUtc) is { } state) parts.Add(state.Text);
            if (NoNumbers(data) is { Length: > 0 } none) parts.Add(none);
        }
        var stale = UsageStaleness.Caption(data, nowUtc);
        if (stale.Length > 0) parts.Add(stale);
        if (ProviderStatusPresentation.IsIncident(data.ServiceStatus)) parts.Add(ProviderStatusPresentation.Description(data.ServiceStatus));
        return string.Join(". ", parts);
    }
}
