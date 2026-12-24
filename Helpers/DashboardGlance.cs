using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// One entry in the dashboard's "Needs attention" list: what it is about ("Codex 5-hour"), its state as a chip ("Out in 5m"), the provider
/// to scroll to when it is clicked, and what to do about it (<paramref name="Hint"/>, for the tooltip).
/// </summary>
public sealed record AttentionItem(string Name, ChipState Chip, string ProviderId, string? Hint = null);

/// <summary>
/// Pure, cross-provider summary logic for the dashboard: what needs attention, which providers' numbers are old,
/// and whether the all-provider spend adds anything to the panels.
/// No WinUI types, so it is unit tested; the page only formats the results.
/// </summary>
public static class DashboardGlance
{
    /// <summary>When the usage shown was read, if it could not be refreshed since; null while it is fresh (or there is none).</summary>
    public static DateTime? OldReadingUtc(DashboardProvider? provider) => provider is not { Windows.Count: > 0 } ? null
        : provider.AuthRequired || provider.SignInExpired || provider.UsageIsStale ? provider.LastSuccessfulUsageFetchUtc ?? provider.FetchedAtUtc
        : provider.OldReadingUtc;

    /// <summary>The account has no working sign-in: missing, rejected or expired.</summary>
    public static bool IsSignedOut(DashboardProvider? provider) => provider is { AuthRequired: true } or { SignInExpired: true };

    /// <summary>"Claude weekly": a window named with its provider, for cross-provider lists.</summary>
    public static string WindowLabel(DashboardProvider provider, DashboardWindow window) =>
        string.IsNullOrWhiteSpace(window.Title) ? provider.DisplayName : $"{provider.DisplayName} {WindowTitles.AfterProvider(window.Title)}";

    /// <summary>
    /// The attention list, worst first: accounts that cannot be read, outages, limits reached, then limits that run out before they
    /// reset (the soonest first) and the rest. One entry a window, with the chip its card shows. Empty when everything is fine.
    /// </summary>
    public static IReadOnlyList<AttentionItem> Attention(IReadOnlyList<DashboardProvider>? providers, DateTime nowUtc)
    {
        List<AttentionItem> unread = [], outages = [], reached = [], nearly = [], disruptions = [], old = [];
        List<(double Minutes, AttentionItem Item)> runsOut = [];
        foreach (var p in providers ?? [])
        {
            if (ProviderStatusPresentation.IsIncident(p.ServiceStatus))
            {
                var error = ProviderStatusPresentation.Severity(p.ServiceStatus) == ProviderStatusSeverity.Error;
                (error ? outages : disruptions).Add(new($"{p.DisplayName} service",
                    new(error ? PaceMark.AtLimit : PaceMark.RunsOut, ProviderStatusPresentation.Description(p.ServiceStatus)), p.Id));
            }
            if (IsSignedOut(p))
            {
                // One entry for the account; what its limits were is not a live warning
                unread.Add(new(p.DisplayName, new(PaceMark.AtLimit, "Signed out"), p.Id, p.AuthHint));
                continue;
            }
            var reading = OldReadingUtc(p);
            if (!string.IsNullOrWhiteSpace(p.Error)) unread.Add(new(p.DisplayName, new(PaceMark.AtLimit, "Refresh failed"), p.Id, p.Error));
            else if (reading is { } read) old.Add(new(p.DisplayName, new(PaceMark.RunsOut, StaleCaption.Old(read, nowUtc)), p.Id));

            foreach (var window in p.Windows)
                Line(WindowLabel(p, window), WindowLine.For(window, nowUtc, reading), window.Pace.MinutesToLimit, p.Id);
            if (p.ApiCredits is { State: ApiCreditsState.Ok } api)
            {
                if (api.IsOverBudget)
                    reached.Add(new("API credits", new(PaceMark.AtLimit, $"Over by {CostFormatter.Money(api.SpentUsd - api.MonthlyUsd)}"), p.Id));
                else Line("API credits", WindowLine.For(api, nowUtc), double.MaxValue, p.Id);
            }
        }
        return [.. unread, .. outages, .. reached, .. runsOut.OrderBy(r => r.Minutes).Select(r => r.Item), .. nearly, .. disruptions, .. old];

        void Line(string name, WindowLine line, double minutesToLimit, string providerId)
        {
            if (line.Mark == PaceMark.AtLimit) reached.Add(new(name, new(line.Mark, line.AtReset), providerId));
            else if (line.Mark == PaceMark.RunsOut) runsOut.Add((minutesToLimit, new(name, new(line.Mark, line.AtReset), providerId)));
            else if (line.UsedPercent >= UsageThresholds.Critical) nearly.Add(new(name, new(PaceMark.AtLimit, $"{line.Percent} used"), providerId));
        }
    }

    /// <summary>Nothing needs attention, and at least one provider has reported usage to say so about.</summary>
    public static bool IsAllClear(IReadOnlyList<DashboardProvider>? providers, DateTime nowUtc) =>
        providers != null && providers.Any(p => p.Windows.Count > 0) && Attention(providers, nowUtc).Count == 0;

    /// <summary>What a card without any usage says; empty when it has usage, is being refreshed (the header says so) or has a banner that explains it.</summary>
    public static string NoUsageText(DashboardProvider? provider) =>
        provider == null || provider.Windows.Count > 0 || provider.IsLoading || IsSignedOut(provider) || !string.IsNullOrWhiteSpace(provider.Error)
            ? string.Empty : "No usage yet";

    /// <summary>
    /// The all-provider spend only adds information when two or more providers report cost;
    /// with one provider it would repeat that provider's own numbers.
    /// </summary>
    public static bool ShowCombinedSpend(IReadOnlyList<DashboardProvider>? providers) =>
        providers != null && providers.Count(p => p.Cost != null) >= 2;
}
