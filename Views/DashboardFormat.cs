using System.Globalization;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AgentsWinBar.Views;

/// <summary>
/// Presentation helpers for the dashboard: pure formatting of snapshot values for x:Bind function bindings.
/// Nothing here computes data (the snapshot already did); it only turns values into text, colours and visibility.
/// </summary>
internal static class DashboardFormat
{
    private static readonly Color AmberColor = Color.FromArgb(255, 255, 185, 0);
    private static readonly Color RedColor = Color.FromArgb(255, 232, 17, 35);
    private static readonly Color GreenColor = Color.FromArgb(255, 16, 163, 127);
    private static readonly Color GreyColor = Color.FromArgb(255, 156, 163, 175);

    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisNot(bool hidden) => hidden ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisText(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisNotNull(object? value) => value == null ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisCount(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisEmpty(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public static string Percent(double value) => $"{FormatPercent(value):F0}%";
    private static double FormatPercent(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
    public static double Time(double? elapsedPercent) => elapsedPercent is { } value && double.IsFinite(value) ? DashboardValues.Percent(value) : -1;

    public static string Money(decimal value, string currency) => CostFormatter.Money(value, currency);
    public static string Tokens(long tokens) => CostFormatter.Tokens(tokens);
    public static string TokenCount(long tokens) => $"{CostFormatter.Tokens(tokens)} tokens";
    public static string MoneyOrDash(decimal? value, string currency) => value.HasValue ? CostFormatter.Money(value.Value, currency) : "—";

    /// <summary>"Sat 4 Oct, 9:00 PM" in the user's timezone, or an em dash when unknown.</summary>
    public static string Local(DateTime? utc)
    {
        if (utc is not { } value) return "—";
        var local = TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(value), TimeZoneInfo.Local);
        return local.ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture);
    }

    public static string LocalTime(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(utc), TimeZoneInfo.Local)
            .ToString("h:mm:ss tt", CultureInfo.CurrentCulture);

    /// <summary>"12:42 AM": the toolbar's time, where seconds are noise.</summary>
    public static string LocalClock(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(utc), TimeZoneInfo.Local)
            .ToString("h:mm tt", CultureInfo.CurrentCulture);

    public static string LocalDate(DateTime? utc)
    {
        if (utc is not { } value) return "—";
        return TimeZoneInfo.ConvertTimeFromUtc(DashboardValues.Utc(value), TimeZoneInfo.Local)
            .ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }

    /// <summary>"2m ago", "3h ago" relative to now.</summary>
    public static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - DashboardValues.Utc(utc);
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalSeconds < 45 ? "just now"
            : span.TotalMinutes < 60 ? $"{(int)Math.Round(span.TotalMinutes)}m ago"
            : span.TotalHours < 48 ? $"{(int)span.TotalHours}h {span.Minutes}m ago"
            : $"{(int)span.TotalDays}d ago";
    }

    public static string In(DateTime? utc)
    {
        if (utc is not { } value) return "—";
        var span = DashboardValues.Utc(value) - DateTime.UtcNow;
        if (span <= TimeSpan.Zero) return "now";
        return span.TotalMinutes < 1 ? "<1m" : "in " + PaceCalculator.FormatDuration(span.TotalMinutes);
    }

    // Provider service status
    public static Brush StatusBrush(ProviderStatus? status) => Controls.ProviderStatusVisuals.CreateBrush(status);
    public static string StatusText(ProviderStatus? status) => ProviderStatusPresentation.Description(status);
    /// <summary>What is wrong; empty while all is well, where the green dot says it.</summary>
    public static string StatusShort(ProviderStatus? status) => status?.Indicator == ProviderStatusIndicator.None ? string.Empty : StatusText(status);
    public static Visibility VisStatusShort(ProviderStatus? status) => VisText(StatusShort(status));
    public static string StatusChecked(ProviderStatus? status) => status?.UpdatedAt is { } at
        ? $"Status page updated {Ago(at)}" : status == null ? "No status reported" : string.Empty;
    /// <summary>The "status page updated" line, replaced by the stale caption when the status is last-known-good.</summary>
    public static string StatusChecked(DashboardProvider? provider) => provider == null ? string.Empty
        : StaleCaption.StatusLine(provider.StatusIsStale, provider.LastSuccessfulStatusFetchUtc, DateTime.UtcNow,
            StatusChecked(provider.ServiceStatus));
    // Incident detail (banner lines and status dot tooltips); all empty/collapsed when the provider has no incident detail.
    public static string IncidentTitle(DashboardProvider? provider) => StatusDetailCaption.BannerTitle(provider);
    public static Visibility VisIncidentTitle(DashboardProvider? provider) => VisText(IncidentTitle(provider));
    public static string IncidentBody(DashboardProvider? provider) =>
        provider?.ServiceStatus is { Indicator: not ProviderStatusIndicator.None } ? IncidentCaption.UpdateBody(provider) : string.Empty;
    public static Visibility VisIncidentBody(DashboardProvider? provider) => VisText(IncidentBody(provider));
    public static string IncidentAge(DashboardProvider? provider) =>
        provider?.ServiceStatus is { Indicator: not ProviderStatusIndicator.None } ? IncidentCaption.AgeText(provider, DateTime.UtcNow) : string.Empty;
    public static Visibility VisIncidentAge(DashboardProvider? provider) => VisText(IncidentAge(provider));
    /// <summary>Status dot tooltip: description, incident title, update text and update age.</summary>
    public static string StatusTip(DashboardProvider? provider) => StatusDetailCaption.Tooltip(provider, DateTime.UtcNow);
    public static Uri? StatusUri(ProviderStatus? status) => ProviderStatusPresentation.StatusPageUri(status);
    public static Visibility StatusLink(ProviderStatus? status) => VisNotNull(ProviderStatusPresentation.StatusPageUri(status));

    public static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    /// <summary>The usage meters' own colours, shared by everything the dashboard draws per limit.</summary>
    public static readonly SolidColorBrush NormalBrush = new(Color.FromArgb(255, 0, 120, 212));
    public static readonly SolidColorBrush WarningBrush = new(AmberColor);
    public static readonly SolidColorBrush CriticalBrush = new(RedColor);
    public static SolidColorBrush LevelBrush(double usedPercent) => UsageThresholds.Level(usedPercent) switch { 2 => CriticalBrush, 1 => WarningBrush, _ => NormalBrush };
    private static readonly Dictionary<string, SolidColorBrush> ProviderBrushes = new(StringComparer.Ordinal);

    /// <summary>
    /// Each provider's own colour in the spend charts, whatever its rank: Claude orange, Codex teal, Gemini blue, grey for anything else.
    /// Always beside a name: the orange and the teal are close for some colour-blind readers.
    /// </summary>
    public static SolidColorBrush ProviderBrush(string providerId)
    {
        var provider = DashboardLayoutPlanner.BaseProvider(providerId);
        if (ProviderBrushes.TryGetValue(provider, out var brush)) return brush;
        return ProviderBrushes[provider] = new SolidColorBrush(provider switch
        {
            "claude" => Color.FromArgb(255, 0xD9, 0x77, 0x57),
            "codex" => GreenColor,
            "gemini" => Color.FromArgb(255, 0x42, 0x85, 0xF4),
            _ => GreyColor
        });
    }

    // Set only when different: assigning an equal value still costs a property change and often a layout pass
    public static void SetText(Microsoft.UI.Xaml.Controls.TextBlock block, string text)
    {
        if (!string.Equals(block.Text, text, StringComparison.Ordinal)) block.Text = text;
    }
    public static void SetText(Microsoft.UI.Xaml.Documents.Run run, string text)
    {
        if (!string.Equals(run.Text, text, StringComparison.Ordinal)) run.Text = text;
    }
    public static void SetVisible(UIElement element, bool visible)
    {
        if (element.Visibility != Vis(visible)) element.Visibility = Vis(visible);
    }

    public static Geometry Icon(string? providerId) => ProviderIcons.GetGeometry(providerId ?? string.Empty);
    public static string ProviderName(string providerId) => ProviderIcons.GetDisplayName(providerId);
    public static string RefreshTitle(int count) => count == 0 ? "REFRESH LOG" : $"REFRESH LOG · LAST {count}";

    /// <summary>
    /// The provider header's one freshness line: "2m ago", or how old the numbers are when they are last-known ("3h old", beside the
    /// warning mark). The exact times and the source are in the tooltip (<see cref="FreshnessTip"/>).
    /// </summary>
    public static string FreshnessLine(DashboardProvider? provider)
    {
        if (provider == null) return string.Empty;
        return provider.IsLoading ? "Refreshing…"
            : provider.AuthRequired && provider.Windows.Count == 0 ? "No numbers"
            : provider.AuthRequired || provider.UsageIsStale ? StaleCaption.Old(provider.LastSuccessfulUsageFetchUtc, DateTime.UtcNow)
            : provider.OldReadingUtc is { } reading ? StaleCaption.Old(reading, DateTime.UtcNow)
            : Ago(provider.FetchedAtUtc);
    }

    /// <summary>Tooltip for the freshness line: exact times and the source.</summary>
    public static string FreshnessTip(DashboardProvider? provider) => provider == null ? string.Empty
        : string.Join('\n', new[]
        {
            $"Checked: {Local(provider.FetchedAtUtc)}",
            provider.Windows.Count > 0 && (provider.AuthRequired || provider.UsageIsStale) && provider.LastSuccessfulUsageFetchUtc is { } good ? $"Numbers from: {Local(good)}" : null,
            provider.OldReadingUtc is { } reading ? $"Numbers from: {Local(reading)}, when the provider last read them" : null,
            provider.Cost?.IsStale == true ? $"Costs: {CostStale(provider.Cost)}" : null,
            provider.StatusIsStale ? StaleCaption.StatusText(true, provider.LastSuccessfulStatusFetchUtc, DateTime.UtcNow) : null,
            string.IsNullOrWhiteSpace(provider.Source) ? null : $"Source: {provider.Source}"
        }.Where(line => !string.IsNullOrWhiteSpace(line)));

    /// <summary>Normal freshness text, or collapsed when the stale (amber) variant shows instead.</summary>
    public static Visibility VisFresh(DashboardProvider? provider) => Vis(provider != null && !provider.AuthRequired && !DashboardGlance.IsStale(provider));
    public static Visibility VisStale(DashboardProvider? provider) => Vis(provider is { AuthRequired: true } || DashboardGlance.IsStale(provider));

    // Signed out: the banner replaces the generic fetch-error banner, and the last-known numbers are dimmed so they read as old.
    public static bool IsSignedOut(DashboardProvider? provider) => provider is { AuthRequired: true };
    public static Visibility VisSignedOut(DashboardProvider? provider) => Vis(IsSignedOut(provider));
    public static string SignedOutHint(DashboardProvider? provider) =>
        string.IsNullOrWhiteSpace(provider?.AuthHint) ? "Sign in again to keep usage up to date." : provider!.AuthHint!;
    /// <summary>The Sign in button starts a provider's own sign-in; additional accounts sign in outside the app.</summary>
    public static Visibility VisSignInButton(DashboardProvider? provider) =>
        Vis(provider?.Id is { Length: > 0 } id && ProviderConstants.IsValidProvider(id));
    public static string SignInButtonName(DashboardProvider? provider) =>
        string.IsNullOrWhiteSpace(provider?.DisplayName) ? "Sign in" : $"Sign in to {provider!.DisplayName}";
    public static bool HasFetchError(DashboardProvider? provider) => provider is { AuthRequired: false } && HasText(provider.Error);
    public static Visibility VisFetchError(DashboardProvider? provider) => Vis(HasFetchError(provider));
    public static double StaleNumbersOpacity(DashboardProvider? provider) => provider is { AuthRequired: true } ? 0.55 : 1;

    /// <summary>The header's service status: shown only when the provider reported a known status.</summary>
    public static Visibility VisStatus(ProviderStatus? status) => Vis(status is { Indicator: not ProviderStatusIndicator.Unknown });
    public static Visibility VisStatusLink(ProviderStatus? status) => Vis(VisStatus(status) == Visibility.Visible && StatusUri(status) != null);
    public static Visibility VisStatusPlain(ProviderStatus? status) => Vis(VisStatus(status) == Visibility.Visible && StatusUri(status) == null);
    /// <summary>Status dot tooltip: detail plus when the status page was last updated (or that it is last-known).</summary>
    public static string StatusHeaderTip(DashboardProvider? provider) => provider == null ? string.Empty
        : string.Join('\n', new[] { StatusTip(provider), StatusChecked(provider) }.Where(line => !string.IsNullOrWhiteSpace(line)).Distinct());

    /// <summary>The incident banner only shows when there is incident detail beyond the header's status description.</summary>
    public static bool HasIncident(DashboardProvider? provider) =>
        provider != null && ProviderStatusPresentation.ShowBanner(provider.ServiceStatus) &&
        (!string.IsNullOrWhiteSpace(IncidentTitle(provider)) || !string.IsNullOrWhiteSpace(IncidentBody(provider)));
    public static Visibility VisIncident(DashboardProvider? provider) => Vis(HasIncident(provider));
    public static string IncidentHeading(DashboardProvider? provider) =>
        VisIncidentTitle(provider) == Visibility.Visible ? IncidentTitle(provider) : StatusText(provider?.ServiceStatus);
    public static Microsoft.UI.Xaml.Controls.InfoBarSeverity IncidentSeverity(ProviderStatus? status) =>
        ProviderStatusPresentation.Severity(status) == ProviderStatusSeverity.Error
            ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning;
    public static bool HasText(string? text) => !string.IsNullOrWhiteSpace(text);

    public static string NoUsageText(DashboardProvider? provider) => DashboardGlance.NoUsageText(provider);
    public static Visibility VisNoUsage(DashboardProvider? provider) => VisText(NoUsageText(provider));

    // Usage window rows
    /// <summary>"5h window · 62% elapsed · moved 2m ago".</summary>
    public static string WindowDetail(DashboardWindow? window) => window == null ? string.Empty : string.Join(" · ", new[]
    {
        window.WindowMinutes > 0 ? $"{WindowLine.Length(window.WindowMinutes)} window" : null,
        window.ElapsedPercent is double elapsed && double.IsFinite(elapsed) ? $"{DashboardValues.Percent(elapsed):F0}% elapsed" : null,
        window.LastChangedAtUtc is { } moved ? $"moved {Ago(moved)}" : null
    }.OfType<string>());
    public static Visibility VisSeriesReady(BurndownSeries? series) => Vis(series is { IsReady: true });
    public static Visibility VisSeriesMissing(BurndownSeries? series) => Vis(series is not { IsReady: true });
    /// <summary>Why there is no chart, for the tooltip of its "No data yet".</summary>
    public static string NoSeriesText(BurndownSeries? series)
    {
        var samples = Plural(series?.SampleCount ?? 0, "sample");
        var reason = series?.Message;
        return string.IsNullOrWhiteSpace(reason)
            ? $"No history chart yet ({samples})"
            : $"No history chart yet: {char.ToLowerInvariant(reason[0])}{reason[1..]} ({samples})";
    }

    /// <summary>Caption under the cost heading when totals are last-known-good; empty when fresh.</summary>
    public static string CostStale(DashboardCost? cost) => cost == null ? string.Empty
        : cost.IsStale ? StaleCaption.Old(cost.LastSuccessfulFetchUtc, DateTime.UtcNow) : string.Empty;
    public static string CostStaleTip(DashboardCost? cost) => cost?.LastSuccessfulFetchUtc is { } at
        ? $"The last scan of the logs failed. These costs are from {Local(at)}." : "The last scan of the logs failed. These costs are from an earlier one.";
    public static Visibility VisCostStale(DashboardCost? cost) => VisText(CostStale(cost));

    // The owner's cost period (Data.Cost.RangeDays): the second cost tile with its change, and the breakdown headings.
    // With Today picked the tile is yesterday: a whole day against part of one is no trend
    public static Visibility VisRangeTile(DashboardCost? cost) => Vis(cost is { RangeDays: > 1 } or { PreviousRangeCost: not null });
    public static string RangeTileMoney(DashboardCost? cost) => cost == null ? string.Empty
        : Money(cost.RangeDays > 1 ? cost.RangeCost : cost.PreviousRangeCost ?? 0, cost.Currency);
    public static string RangeTileTokens(DashboardCost? cost) => cost is { RangeDays: > 1 } ? TokenCount(cost.RangeTokens) : string.Empty;
    public static string RangeTileLabel(DashboardCost? cost) => cost == null ? string.Empty
        : cost.RangeDays <= 1 ? "Yesterday" : cost.RangeCoveredFrom is { } from ? $"Since {from:d MMM}" : DashboardInsights.RangeShortLabel(cost.RangeDays);
    public static string RangeTileTip(DashboardCost? cost) => string.Join('\n', new[]
    {
        RangeTrendTip(cost),
        cost?.RangeCoveredFrom is { } from ? $"{DashboardInsights.RangeLabel(cost.RangeDays)} picked; cost data starts on {from:d MMM yyyy}, so this covers less" : null,
        "Estimated from the session logs on this PC at list prices. Not your bill."
    }.Where(line => !string.IsNullOrEmpty(line)));
    /// <summary>"48%" beside its arrow; empty without a period to compare with, or for today.</summary>
    public static string RangeTrend(DashboardCost? cost) => cost is not { RangeDays: > 1 } ? string.Empty
        : DashboardInsights.TrendShort(cost.RangeCost, cost.PreviousRangeCost, cost.RangeDays);
    /// <summary>"Up 48% on the previous 30 days".</summary>
    public static string RangeTrendTip(DashboardCost? cost) => cost is not { RangeDays: > 1 } ? string.Empty
        : DashboardInsights.TrendText(cost.RangeCost, cost.PreviousRangeCost, cost.RangeDays, cost.Currency) ?? string.Empty;
    public static Visibility VisRangeTrend(DashboardCost? cost) => VisText(RangeTrend(cost));
    /// <summary>Arrow up or down beside the change; none when about the same ("≈" says it).</summary>
    public static string RangeTrendGlyph(DashboardCost? cost) => cost == null ? string.Empty
        : TrendGlyph(DashboardInsights.TrendDirection(cost.RangeCost, cost.PreviousRangeCost, cost.RangeDays));
    public static string TrendGlyph(int? direction) => direction switch { null or 0 => string.Empty, > 0 => "\uE74A", _ => "\uE74B" };
    /// <summary>"Token mix (7 days)", "Top models (today)".</summary>
    public static string RangeHeading(string title, DashboardCost? cost) =>
        $"{title} ({(cost is { RangeDays: <= 1 } ? "today" : DashboardInsights.RangeShortLabel(cost?.RangeDays ?? DashboardViewSettings.DefaultRangeDays))})";

    // Claude Platform API credits (Data.ApiCredits); every helper tolerates null so x:Bind can pass the property directly.
    public static Visibility VisApiOk(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok });
    public static Visibility VisApiMessage(ApiCreditsInfo? info) => info is { State: not ApiCreditsState.Ok and not ApiCreditsState.NoKey } ? VisText(info.Message) : Visibility.Collapsed;
    public static Visibility VisApiKeyLink(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.NoKey or ApiCreditsState.Rejected });
    public static Visibility VisApiNoKey(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.NoKey });
    public static Visibility VisApiStale(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok, IsStale: true });
    public static Visibility VisApiPace(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok, PaceUsdPerDay: > 0 });
    public static string ApiSpent(ApiCreditsInfo? info) => info == null ? string.Empty : Money(info.SpentUsd, "USD");
    public static string ApiOf(ApiCreditsInfo? info) => info == null ? string.Empty : $"of {Money(info.MonthlyUsd, "USD")}";
    public static string ApiRemaining(ApiCreditsInfo? info) => info == null ? string.Empty
        : info.IsOverBudget || info.RemainingUsd < 0 ? $"Over budget by {Money(-info.RemainingUsd, "USD")}" : Money(info.RemainingUsd, "USD");
    public static string ApiResets(ApiCreditsInfo? info)
    {
        if (info == null) return string.Empty;
        var resetUtc = DateTime.SpecifyKind(info.CycleEnd.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(resetUtc, TimeZoneInfo.Local);
        return $"{local.ToString("ddd d MMM", CultureInfo.CurrentCulture)} · in {Plural(Math.Max(1, info.DaysLeft), "day")}";
    }
    /// <summary>"$4.42/day": the spend a day that uses the credits up exactly at the reset.</summary>
    public static string ApiPace(ApiCreditsInfo? info) => info == null ? string.Empty : $"{Money(info.PaceUsdPerDay, "USD")}/day";
    public static string ApiResetsIn(ApiCreditsInfo? info) => info == null ? string.Empty : $"{Math.Max(1, info.DaysLeft)}d";
    public static string ApiUpdated(ApiCreditsInfo? info) => info?.FetchedAtUtc is { } at ? $"{Local(at)} · {Ago(at)}" : "—";
    public static string ApiAutomationName(ApiCreditsInfo? info) => info is { State: ApiCreditsState.Ok }
        ? $"API credits: {ApiSpent(info)} {ApiOf(info)}, {info.PercentUsed:F0}% used, {ApiLeft(info)}, resets {ApiResets(info)}" + (info.PaceUsdPerDay > 0 ? $", budget {ApiPace(info)}" : string.Empty)
        : "API credits";
    public static Visibility VisApiBreakdown(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok, HasBreakdown: true });
    public static Visibility VisApiUnattributed(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok, HasBreakdown: true, UnattributedUsd: >= 0.005m });
    public static string ApiUnattributed(ApiCreditsInfo? info) => info == null ? string.Empty : Money(info.UnattributedUsd, "USD");
    /// <summary>A member's share of the pool: "0%" for nothing, "&lt;1%" for a non-zero amount under one percent, else rounded.</summary>
    public static string ApiShare(decimal spent, decimal pool)
    {
        if (spent <= 0 || pool <= 0) return "0%";
        var percent = spent / pool * 100;
        return percent < 1 ? "<1%" : $"{decimal.Round(percent, MidpointRounding.AwayFromZero):0}%";
    }
    /// <summary>The API section: hidden without data; the "no key" how-to only shows with the panel's details open.</summary>
    public static Visibility VisApiSection(ApiCreditsInfo? info, bool details) =>
        Vis(info != null && (info.State != ApiCreditsState.NoKey || details));
    public static string ApiLeft(ApiCreditsInfo? info) => info == null ? string.Empty
        : info.IsOverBudget || info.RemainingUsd < 0 ? $"Over by {Money(-info.RemainingUsd, "USD")}" : $"{Money(info.RemainingUsd, "USD")} left";
    public static Visibility VisApiLeftOk(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok, IsOverBudget: false, RemainingUsd: >= 0 });
    public static Visibility VisApiLeftOver(ApiCreditsInfo? info) => Vis(info is { State: ApiCreditsState.Ok } && (info.IsOverBudget || info.RemainingUsd < 0));
    public static string ApiStaleText(ApiCreditsInfo? info) => info?.FetchedAtUtc is { } at
        ? StaleCaption.Old(at, DateTime.UtcNow) : "Old";
    /// <summary>The section's facts in full: spent, reset, budget, and when and where they were read.</summary>
    public static string ApiUpdatedTip(ApiCreditsInfo? info) => info == null ? string.Empty : string.Join('\n', new[]
    {
        $"Spent this billing cycle: {ApiSpent(info)} {ApiOf(info)} ({info.PercentUsed:F0}%)",
        $"Resets: {ApiResets(info)}",
        info.PaceUsdPerDay > 0 ? $"Budget: {ApiPace(info)} uses it all by the reset" : null,
        info.IsStale ? "The Anthropic API did not answer: these are the last known numbers" : null,
        info.FetchedAtUtc is { } at ? $"Read from the Anthropic Cost API {Ago(at)}, {Local(at)}" : "Read from the Anthropic Cost API"
    }.OfType<string>());
    public static Uri ApiBillingUri() => new(ApiCreditsInfo.BillingUrl);
    public static Uri ApiAdminKeysUri() => new(ApiCreditsInfo.AdminKeysUrl);
    /// <summary>
    /// The one compact line shown without a key (in the details): what is missing and where to add it. The state's own
    /// message names the environment variable, so it is not shown here; Settings sets the key up instead.
    /// </summary>
    public static string ApiNoKeyText(ApiCreditsInfo? info) => ApiNoKeyHelp();
    public static string ApiNoKeyHelp() =>
        "No Anthropic Admin key is set up. Add one in Settings to see your organization's API spend against a monthly budget.";

    /// <summary>How far through the billing cycle (CycleStart to CycleEnd, whole UTC days) <paramref name="utcNow"/> is, 0-100; null when the cycle is unknown.</summary>
    public static double? ApiElapsedPercent(ApiCreditsInfo? info, DateTime utcNow)
    {
        if (info == null || info.CycleEnd <= info.CycleStart) return null;
        var start = info.CycleStart.ToDateTime(TimeOnly.MinValue);
        var end = info.CycleEnd.ToDateTime(TimeOnly.MinValue);
        var now = DashboardValues.Utc(utcNow);
        var fraction = (now - start).TotalDays / (end - start).TotalDays;
        return Math.Clamp(fraction * 100, 0, 100);
    }
    /// <summary>The API meter's time-elapsed layer, in the 0-100 / -1 form <c>UsageMeter.TimePercent</c> takes.</summary>
    public static double ApiTime(ApiCreditsInfo? info) => Time(ApiElapsedPercent(info, DateTime.UtcNow));

    // Gemini API spend (Data.GeminiApi, set only on the gemini provider); every helper tolerates null so x:Bind can pass the property directly.
    /// <summary>Route lines and per-model rows under this amount are not shown.</summary>
    internal const decimal GeminiMinShown = 0.005m;
    public static Visibility VisGeminiSection(GeminiApiSpendInfo? info) =>
        Vis(info is { State: GeminiApiSpendState.Ok or GeminiApiSpendState.Unavailable });
    public static Visibility VisGeminiOk(GeminiApiSpendInfo? info) => Vis(info is { State: GeminiApiSpendState.Ok });
    public static Visibility VisGeminiUnavailable(GeminiApiSpendInfo? info) => Vis(info is { State: GeminiApiSpendState.Unavailable });
    public static string GeminiMessage(GeminiApiSpendInfo? info) =>
        string.IsNullOrWhiteSpace(info?.Message) ? "The Gemini spend log could not be read." : info.Message!;
    public static string GeminiTotal(GeminiApiSpendInfo? info) => info == null ? string.Empty : Money(info.TotalUsd, "USD");
    public static string GeminiCalls(GeminiApiSpendInfo? info) => info == null ? string.Empty : Plural(info.Calls, "call");
    public static string GeminiAutomationName(GeminiApiSpendInfo? info) => info is { State: GeminiApiSpendState.Ok }
        ? $"Gemini API spend this month: {GeminiTotal(info)}, {GeminiCalls(info)}" : "Gemini API spend this month";
    public static Visibility VisGeminiAiStudio(GeminiApiSpendInfo? info) => Vis(info is { AiStudioUsd: >= GeminiMinShown });
    public static Visibility VisGeminiVertex(GeminiApiSpendInfo? info) => Vis(info is { VertexUsd: >= GeminiMinShown });
    public static Visibility VisGeminiUnrecorded(GeminiApiSpendInfo? info) => Vis(info is { UnrecordedRouteUsd: >= GeminiMinShown });
    public static string GeminiAiStudio(GeminiApiSpendInfo? info) => info == null ? string.Empty : Money(info.AiStudioUsd, "USD");
    public static string GeminiVertex(GeminiApiSpendInfo? info) => info == null ? string.Empty : Money(info.VertexUsd, "USD");
    public static string GeminiUnrecorded(GeminiApiSpendInfo? info) => info == null ? string.Empty : Money(info.UnrecordedRouteUsd, "USD");
    /// <summary>"Last call 3h 5m ago"; empty when unknown.</summary>
    public static string GeminiCaption(GeminiApiSpendInfo? info) => info?.LastCallUtc is { } last ? $"Last call {Ago(last)}" : string.Empty;
    /// <summary>"GEMINI API · DEC": the calendar month the total covers.</summary>
    public static string GeminiHeading(GeminiApiSpendInfo? info) => info is { State: GeminiApiSpendState.Ok }
        ? $"GEMINI API · {info.MonthStart.ToString("MMM", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture)}" : "GEMINI API";
    public static string GeminiTip(GeminiApiSpendInfo? info) => $"{GeminiAutomationName(info)}\n" +
        "Estimated from the token counts in the local spend log at list prices, cached input at the cache rate.\nCredits and prepaid balances are not subtracted.";
    /// <summary>"gemini-4-neon" becomes "Gemini 4 Neon" (hyphenated parts become capitalised words); any other name is returned unchanged.</summary>
    public static string GeminiModelLabel(string? model)
    {
        const string prefix = "gemini-4-";
        if (model == null || !model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || model.Length == prefix.Length) return model ?? string.Empty;
        var words = model[prefix.Length..].Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        var rest = string.Join(' ', words);
        return rest.Length == 0 ? model : $"Gemini 4 {rest}";
    }

    // Summary "Needs attention" entries
    public static string AttentionText(string? label, string? detail, string? hint) =>
        string.IsNullOrWhiteSpace(hint) ? $"{label}: {detail}" : $"{label}: {detail}\n{hint}";
    public static Visibility VisCritical(AttentionSeverity severity) => Vis(severity == AttentionSeverity.Critical);
    public static Visibility VisCaution(AttentionSeverity severity) => Vis(severity != AttentionSeverity.Critical);

    public static Brush OkBrush(bool ok) => new SolidColorBrush(ok ? GreenColor : RedColor);
    public static string OkGlyph(bool ok) => ok ? "" : "";   // check / cancel
    public static string Duration(int ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} s";
    public static string Bytes(long bytes) => bytes < 1024 ? $"{bytes} B"
        : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";
    public static string OnOff(bool on) => on ? "On" : "Off";
    public static Brush OnOffBrush(bool on) => new SolidColorBrush(on ? GreenColor : GreyColor);
    public static string Seconds(int seconds) => seconds % 60 == 0 && seconds >= 60 ? $"{seconds / 60} min" : $"{seconds} s";
    public static string Unknown(string? text) => string.IsNullOrWhiteSpace(text) ? "Unknown" : text!;
    public static string Plural(int count, string singular, string? plural = null) =>
        $"{count.ToString("#,0", CultureInfo.InvariantCulture)} {(count == 1 ? singular : plural ?? singular + "s")}";
}
