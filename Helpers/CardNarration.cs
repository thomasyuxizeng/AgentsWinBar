using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>What a flyout card says when there are no numbers to draw, and the one line a screen reader gets for the whole card.</summary>
public static class CardNarration
{
    /// <summary>The card's line in place of its bars. Only a problem is worth a warning mark (see <see cref="IsProblem"/>).</summary>
    public static string NoNumbers(UsageData data) =>
        data.AuthRequired ? "Sign-in needed"
        : data.SignInExpired ? "Sign-in expired"
        : data.HasError ? "Couldn't load usage"
        : data.IsLoading ? "Reading usage…"
        : "No usage yet";

    public static bool IsProblem(UsageData data) => data.AuthRequired || data.SignInExpired || data.HasError;

    /// <summary>What went wrong in the provider's or the reader's own words; empty when that is not known.</summary>
    public static string ProblemDetail(UsageData data) =>
        (data.AuthRequired && !string.IsNullOrWhiteSpace(data.AuthMessage) ? data.AuthMessage : data.Error)?.Trim() ?? string.Empty;

    /// <summary>"Claude · Work. Session 62% used, resets in 1h 47m. Weekly 78% used, resets in 2d 3h, runs out in 1d 8h. Stale · last updated 2h ago".</summary>
    public static string Card(string name, UsageData data, DateTime nowUtc)
    {
        var parts = new List<string> { name };
        void Window(string title, UsageWindow? window)
        {
            if (window == null) return;
            var reset = window.ResetText;
            // The card's warning mark, in words
            var pace = PaceCalculator.Project(window.Percent, window.WindowMinutes, window.ResetAt, nowUtc);
            parts.Add($"{title} {window.PercentText} used" + (reset.Length > 0 ? $", {char.ToLowerInvariant(reset[0])}{reset[1..]}" : string.Empty)
                + (pace.Kind == PaceKind.WillRunOut ? $", runs out in {PaceCalculator.FormatDuration(pace.MinutesToLimit)}" : string.Empty));
        }
        Window(data.SessionLabel, data.Session);
        Window(data.WeeklyLabel, data.Weekly);
        if (parts.Count > 1) foreach (var extra in data.ExtraWindows) Window(extra.Title, extra.Window);
        if (parts.Count == 1) parts.Add(NoNumbers(data));
        var stale = UsageStaleness.Caption(data, nowUtc);
        if (stale.Length > 0) parts.Add(stale);
        if (ProviderStatusPresentation.IsIncident(data.ServiceStatus)) parts.Add(ProviderStatusPresentation.Description(data.ServiceStatus));
        return string.Join(". ", parts);
    }
}
