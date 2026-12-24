using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// When the usage numbers a flyout card or taskbar segment shows are old, and what to say about it. Usage only:
/// status-page and cost staleness are not counted here. The same rule as the dashboard's usage staleness
/// (<see cref="UsageData.UsageIsStale"/>), plus a signed-out or expired sign-in whose last numbers are still shown.
/// </summary>
public static class UsageStaleness
{
    /// <summary>Longest error text a tooltip repeats.</summary>
    private const int MaxDetailLength = 200;

    /// <summary>
    /// True when numbers are shown that could not be refreshed. False while nothing is shown, and for a reading restored at
    /// start-up whose first refresh has not answered yet (<see cref="UsageData.UsageAwaitsFirstRefresh"/>), so a launch does not flash the marker.
    /// </summary>
    public static bool IsOld(UsageData? data) =>
        data != null && !data.UsageAwaitsFirstRefresh && ShowsNumbers(data) &&
        (data.UsageIsStale || data.AuthRequired || data.SignInExpired);

    /// <summary>When the numbers shown were read, if they are old (see <see cref="IsOld"/>); null while they are fresh.</summary>
    public static DateTime? OldReadingUtc(UsageData? data) => IsOld(data) ? DashboardValues.Utc(data!.LastSuccessfulFetch ?? data.FetchedAt) : null;

    /// <summary>The account has no working sign-in: missing, rejected or expired.</summary>
    public static bool IsSignedOut(UsageData? data) => data is { AuthRequired: true } or { SignInExpired: true };

    /// <summary>Why the reading is old, in a few words; empty when no reason is known.</summary>
    public static string Reason(UsageData? data) =>
        data == null ? string.Empty
        : data.AuthRequired ? "sign-in needed"
        : data.SignInExpired ? "sign-in expired"
        : data.HasError ? "refresh failed"
        : string.Empty;

    /// <summary>
    /// The one-line caption: "Stale · last updated 19h ago · sign-in expired". Empty when the reading is not old.
    /// The age counts from the last successful reading, not from the failed attempt.
    /// </summary>
    public static string Caption(UsageData? data, DateTime nowUtc)
    {
        if (!IsOld(data)) return string.Empty;
        var text = StaleCaption.Text(true, data!.LastSuccessfulFetch ?? data.FetchedAt, nowUtc);
        var reason = Reason(data);
        return reason.Length > 0 ? $"{text} · {reason}" : text;
    }

    /// <summary>The longer explanation for a tooltip; empty when the reading is not old or there is nothing to add.</summary>
    public static string Tooltip(UsageData? data, DateTime nowUtc)
    {
        if (!IsOld(data)) return string.Empty;
        if (data!.AuthRequired)
            return string.IsNullOrWhiteSpace(data.AuthMessage)
                ? "Sign in again to refresh these numbers. They are from the last successful reading."
                : $"{Shorten(data.AuthMessage)}\nThese numbers are from the last successful reading.";
        if (data.SignInExpired)
            return "The saved sign-in has expired. The provider's own tool renews it, then these numbers refresh. They are from the last successful reading.";
        if (data.HasError)
            return $"The last refresh failed: {Shorten(data.Error)}\nThese numbers are from the last successful reading.";
        return "The last refresh did not return new numbers. These are from the last successful reading.";
    }

    /// <summary>Numbers the card or strip draws: a usage window. Credits alone are not drawn as meters.</summary>
    private static bool ShowsNumbers(UsageData data) =>
        data.Session != null || data.Weekly != null || data.Tertiary != null || data.ExtraWindows?.Count > 0;

    /// <summary>The first line of <paramref name="text"/>, trimmed and cut to <see cref="MaxDetailLength"/>.</summary>
    private static string Shorten(string? text)
    {
        var line = (text ?? string.Empty).Split('\n', 2)[0].Trim();
        return line.Length <= MaxDetailLength ? line : line[..(MaxDetailLength - 1)] + "…";
    }
}
