using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DashboardGlanceTests
{
    [TestMethod]
    public void Attention_SignedOutWithErrorStaleAndHighUsage_ReportsSignOutFirstAndOnlyOnce()
    {
        var signedOut = Provider("claude", Window("Weekly", 99)) with
        {
            AuthRequired = true, AuthHint = "Sign in again in WSL.",
            Error = "Token missing", UsageIsStale = true,
            ServiceStatus = new() { Indicator = ProviderStatusIndicator.Major }
        };
        var items = DashboardGlance.Attention([Provider("codex") with { Error = "Network error" }, signedOut]);
        items.Should().HaveCount(2);
        items[0].Should().Be(new AttentionItem("Signed out", "Claude", AttentionSeverity.Critical, "claude", "Sign in again in WSL."));
        items[1].Label.Should().Be("Fetch failed");
        items[1].Detail.Should().Be("Codex");
    }

    private static readonly DateTime Reset = new(2026, 10, 15, 21, 0, 0, DateTimeKind.Utc);

    private static DashboardWindow Window(string title, double used, DateTime? reset = null, PaceKind pace = PaceKind.OnTrack) =>
        new() { Key = title.ToLowerInvariant(), Title = title, UsedPercent = used, ResetsAtUtc = reset, Pace = new(pace) };

    private static DashboardProvider Provider(string id, params DashboardWindow[] windows) =>
        new() { Id = id, DisplayName = char.ToUpperInvariant(id[0]) + id[1..], Windows = windows };

    private static ApiCreditsInfo Api(double percent, bool over = false) =>
        new() { State = ApiCreditsState.Ok, PercentUsed = percent, IsOverBudget = over, MonthlyUsd = 200 };

    [TestMethod]
    public void Attention_WhenEverythingIsFine_ReturnsEmpty()
    {
        var providers = new[] { Provider("claude", Window("Session", 20)), Provider("codex", Window("Weekly", 74.9)) };

        DashboardGlance.Attention(providers).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_WhenNull_ReturnsEmpty() => DashboardGlance.Attention(null).Should().BeEmpty();

    [TestMethod]
    public void Attention_WhenWindowsNearLimitAndNearlyOut_GroupsByKindAcrossProviders()
    {
        var providers = new[]
        {
            Provider("claude", Window("Session", 10), Window("Weekly", 87)),
            Provider("codex", Window("Session", 95), Window("Weekly", 83))
        };

        var items = DashboardGlance.Attention(providers);

        items.Should().HaveCount(2);
        items[0].Should().Be(new AttentionItem("Nearly out", "Codex Session", AttentionSeverity.Critical, "codex"));
        items[1].Should().Be(new AttentionItem("Near limit", "Claude Weekly, Codex Weekly", AttentionSeverity.Caution, "claude"));
    }

    [TestMethod]
    public void Attention_WhenWindowWillRunOut_ListsItOnceUnderRunsOut()
    {
        var providers = new[] { Provider("codex", Window("Session", 80, pace: PaceKind.WillRunOut)) };

        var items = DashboardGlance.Attention(providers);

        items.Should().ContainSingle().Which.Should().Be(
            new AttentionItem("Runs out early", "Codex Session", AttentionSeverity.Caution, "codex"));
    }

    [TestMethod]
    public void Attention_WhenNearlyOutAndRunningOut_ListsOnlyNearlyOut()
    {
        var providers = new[] { Provider("codex", Window("Session", 92, pace: PaceKind.WillRunOut)) };

        DashboardGlance.Attention(providers).Should().ContainSingle().Which.Label.Should().Be("Nearly out");
    }

    [TestMethod]
    public void Attention_WhenIncidentAndFetchError_OrdersCriticalFirst()
    {
        var minor = Provider("codex") with
        {
            ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Minor, Description = "Partial System Degradation" }
        };
        var failed = Provider("gemini") with { Error = "Request timed out", UsageIsStale = true };

        var items = DashboardGlance.Attention([minor, failed]);

        items.Select(i => i.Label).Should().Equal("Fetch failed", "Codex service");
        items[1].Detail.Should().Be("Partial System Degradation");
        items[1].Severity.Should().Be(AttentionSeverity.Caution);
    }

    [TestMethod]
    public void Attention_WhenMajorIncident_IsCritical()
    {
        var major = Provider("claude") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Major } };

        DashboardGlance.Attention([major]).Should().ContainSingle().Which.Severity.Should().Be(AttentionSeverity.Critical);
    }

    [TestMethod]
    public void Attention_WhenStatusOperationalOrUnknown_AddsNothing()
    {
        var ok = Provider("claude") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.None } };
        var unknown = Provider("codex") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Unknown } };

        DashboardGlance.Attention([ok, unknown]).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_WhenProvidersStale_ListsThemTogetherButNotFailedOnes()
    {
        var providers = new[]
        {
            Provider("claude") with { OldReadingUtc = Reset },
            Provider("codex") with { StatusIsStale = true },
            Provider("gemini") with { Error = "boom", UsageIsStale = true }
        };

        var items = DashboardGlance.Attention(providers);

        items.Should().ContainSingle(i => i.Label == "Stale data").Which.Detail.Should().Be("Claude, Codex");
    }

    [TestMethod]
    public void Attention_WhenApiCreditsOverBudget_IsCritical()
    {
        var claude = Provider("claude") with { ApiCredits = Api(114.6, over: true) with { SpentUsd = 229.13m } };

        DashboardGlance.Attention([claude]).Should().ContainSingle().Which.Should().Be(
            new AttentionItem("API credits", "over by $29.13", AttentionSeverity.Critical, "claude"));
    }

    [TestMethod]
    public void Attention_WhenApiCreditsAboveWarning_IsCaution()
    {
        var claude = Provider("claude") with { ApiCredits = Api(80.9) };

        DashboardGlance.Attention([claude]).Should().ContainSingle().Which.Should().Be(
            new AttentionItem("API credits", "80% used", AttentionSeverity.Caution, "claude"));
    }

    [TestMethod]
    public void Attention_WhenApiCreditsNotOk_AddsNothing()
    {
        var claude = Provider("claude") with { ApiCredits = new ApiCreditsInfo { State = ApiCreditsState.NoKey, PercentUsed = 99 } };

        DashboardGlance.Attention([claude]).Should().BeEmpty();
    }

    [TestMethod]
    public void IsStale_WhenOnlyOldFetch_ReturnsFalse() =>
        DashboardGlance.IsStale(Provider("claude") with { IsStale = true }).Should().BeFalse();

    [TestMethod]
    public void IsStale_WhenCostIsLastKnownGood_ReturnsTrue() =>
        DashboardGlance.IsStale(Provider("claude") with { Cost = new DashboardCost { IsStale = true } }).Should().BeTrue();

    [TestMethod]
    public void IsStale_WhenNull_ReturnsFalse() => DashboardGlance.IsStale(null).Should().BeFalse();

    [TestMethod]
    public void ShowCombinedSpend_WhenOneProviderHasCost_ReturnsFalse()
    {
        var providers = new[] { Provider("claude") with { Cost = new DashboardCost() }, Provider("codex") };

        DashboardGlance.ShowCombinedSpend(providers).Should().BeFalse();
    }

    [TestMethod]
    public void ShowCombinedSpend_WhenTwoProvidersHaveCost_ReturnsTrue()
    {
        var providers = new[] { Provider("claude") with { Cost = new DashboardCost() }, Provider("codex") with { Cost = new DashboardCost() } };

        DashboardGlance.ShowCombinedSpend(providers).Should().BeTrue();
    }

    [TestMethod]
    public void WindowLabel_CombinesProviderAndWindow() =>
        DashboardGlance.WindowLabel(Provider("claude"), Window("Weekly", 1)).Should().Be("Claude Weekly");

    [TestMethod]
    public void Attention_WhenUsedUp_IsAtLimitBeforeNearlyOut()
    {
        var items = DashboardGlance.Attention([Provider("claude", Window("Session", 95)), Provider("codex", Window("Session", 100))]);

        items.Select(i => (i.Label, i.Detail)).Should().Equal(("At limit", "Codex Session"), ("Nearly out", "Claude Session"));
        items.Should().OnlyContain(i => i.Severity == AttentionSeverity.Critical);
    }

    [TestMethod]
    public void IsAllClear_WhenNothingHasReported_IsFalse()
    {
        DashboardGlance.IsAllClear(null).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude")]).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude", Window("Session", 95))]).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude", Window("Session", 20)), Provider("codex")]).Should().BeTrue();
    }

    [TestMethod]
    public void NoUsageText_WhenNoWindows_SaysSo() =>
        DashboardGlance.NoUsageText(Provider("claude")).Should().Be("No usage yet");

    [TestMethod]
    public void NoUsageText_WhenSomethingElseSaysIt_IsEmpty()
    {
        DashboardGlance.NoUsageText(Provider("claude") with { IsLoading = true }).Should().BeEmpty();
        DashboardGlance.NoUsageText(null).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude", Window("Session", 20))).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude") with { AuthRequired = true }).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude") with { Error = "Request timed out" }).Should().BeEmpty();
    }
}
