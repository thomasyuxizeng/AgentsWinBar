using System.Text.RegularExpressions;

namespace AgentsWinBar.Helpers;

/// <summary>Why a refresh failed, in two or three words beside "Refresh failed"; the whole message goes in the tooltip.</summary>
public static partial class RefreshFailure
{
    /// <summary>"HTTP 503", "Too many requests", "No answer", "No connection", or empty when the message says none of these.</summary>
    public static string Short(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return string.Empty;
        if (TooMany().IsMatch(error)) return "Too many requests";
        if (Status().Match(error) is { Success: true } status) return $"HTTP {status.Groups[1].Value}";
        if (NoAnswer().IsMatch(error)) return "No answer";
        return NoConnection().IsMatch(error) ? "No connection" : string.Empty;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\b429\b|too many requests|rate[ -]?limit", Options)] private static partial Regex TooMany();
    [GeneratedRegex(@"\b(?:HTTP|status(?: code)?)\W{0,3}([45]\d\d)\b", Options)] private static partial Regex Status();
    [GeneratedRegex(@"timed?[ -]?out|did not answer|no answer", Options)] private static partial Regex NoAnswer();
    [GeneratedRegex(@"network|connection|could not reach|\bdns\b|no such host|offline", Options)] private static partial Regex NoConnection();
}
