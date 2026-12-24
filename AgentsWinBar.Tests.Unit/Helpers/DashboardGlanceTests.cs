using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DashboardGlanceTests
{
    [TestMethod]
    public void Attention_SignedOutWithErrorStaleAndHighUsage_ReportsOnlyTheSignOut()
    {
        var signedOut = Provider("claude", Window("Weekly", 99)) with
        {
            AuthRequired = true, AuthHint = "Sign in again in WSL.",
            Error = "Token missing", UsageIsStale = true
        };
        var items = DashboardGlance.Attention([Provider("codex") with { Error = "Network error" }, signedOut], Now);
        items.Should().HaveCount(2);
        items[0].Should().Be(new AttentionItem("Codex", new(StateEmphasis.Critical, "Refresh failed"), "codex", "Network error"));
        items[1].Should().Be(new AttentionItem("Claude", new(StateEmphasis.Critical, "Signed out"), "claude", "Sign in again in WSL."));
    }

    private static readonly DateTime Reset = new(2026, 10, 15, 21, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = Reset.AddHours(-2);

    private static DashboardWindow Window(string title, double used, DateTime? reset = null, PaceKind pace = PaceKind.OnTrack, double minutesToLimit = 60) =>
        new() { Key = title.ToLowerInvariant(), Title = title, UsedPercent = used, ResetsAtUtc = reset, Pace = new(pace, MinutesToLimit: minutesToLimit) };

    private static DashboardProvider Provider(string id, params DashboardWindow[] windows) =>
        new() { Id = id, DisplayName = char.ToUpperInvariant(id[0]) + id[1..], Windows = windows };

    private static ApiCreditsInfo Api(double percent, bool over = false) =>
        new() { State = ApiCreditsState.Ok, PercentUsed = percent, IsOverBudget = over, MonthlyUsd = 200 };

    [TestMethod]
    public void Attention_WhenEverythingIsFine_ReturnsEmpty()
    {
        var providers = new[] { Provider("claude", Window("5-hour", 20)), Provider("codex", Window("Weekly", 74.9)) };

        DashboardGlance.Attention(providers, Now).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_WhenNull_ReturnsEmpty() => DashboardGlance.Attention(null, Now).Should().BeEmpty();

    [TestMethod]
    public void Attention_ListsLimitsReachedThenThoseOutWithinTheHour_AndNoLaterForecast()
    {
        var providers = new[]
        {
            Provider("claude", Window("5-hour", 92), Window("Weekly", 78, pace: PaceKind.WillRunOut, minutesToLimit: 1920)),
            Provider("codex", Window("5-hour", 96, pace: PaceKind.WillRunOut, minutesToLimit: 5), Window("Weekly", 100, Now.AddHours(50))),
            Provider("gemini", Window("5-hour", 80, pace: PaceKind.WillRunOut, minutesToLimit: 60), Window("Weekly", 93, pace: PaceKind.WillRunOut, minutesToLimit: 61))
        };

        DashboardGlance.Attention(providers, Now).Should().Equal(
            new AttentionItem("Codex weekly", new(StateEmphasis.Critical, "At limit, back in 2d 2h"), "codex"),
            new AttentionItem("Codex 5-hour", new(StateEmphasis.Chip, "Out in 5m"), "codex"),
            new AttentionItem("Gemini 5-hour", new(StateEmphasis.Chip, "Out in 1h 0m"), "gemini"));
    }

    [TestMethod]
    public void Attention_AWindowThatLastsToItsReset_IsNotListed() =>
        DashboardGlance.Attention([Provider("claude", Window("Weekly", 97))], Now).Should().BeEmpty();

    [TestMethod]
    public void Attention_WhenTheServiceIsOnlyDisturbed_ListsTheFailedRefreshAlone()
    {
        var minor = Provider("codex") with
        {
            ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Minor, Description = "Partial System Degradation" }
        };
        var failed = Provider("gemini") with { Error = "Request timed out", UsageIsStale = true };

        DashboardGlance.Attention([minor, failed], Now).Should().Equal(
            new AttentionItem("Gemini", new(StateEmphasis.Critical, "Refresh failed"), "gemini", "Request timed out"));
    }

    [TestMethod]
    public void Attention_WhenMajorIncident_IsRed()
    {
        var major = Provider("claude") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Major } };

        DashboardGlance.Attention([major], Now).Should().ContainSingle().Which.State.Emphasis.Should().Be(StateEmphasis.Critical);
    }

    [TestMethod]
    public void Attention_WhenStatusOperationalOrUnknown_AddsNothing()
    {
        var ok = Provider("claude") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.None } };
        var unknown = Provider("codex") with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Unknown } };

        DashboardGlance.Attention([ok, unknown], Now).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_WhenUsageIsOld_MakesNoForecastFromIt()
    {
        var old = Provider("claude", Window("5-hour", 80, pace: PaceKind.WillRunOut)) with { OldReadingUtc = Now.AddHours(-19) };
        var statusOnly = Provider("codex", Window("5-hour", 20)) with { StatusIsStale = true };

        DashboardGlance.Attention([old, statusOnly], Now).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_WhenApiCreditsOverBudget_SaysByHowMuch()
    {
        var claude = Provider("claude") with { ApiCredits = Api(114.6, over: true) with { SpentUsd = 229.13m } };

        DashboardGlance.Attention([claude], Now).Should().Equal(new AttentionItem("API credits", new(StateEmphasis.Critical, "Over by $29.13"), "claude"));
    }

    [TestMethod]
    public void Attention_WhenApiCreditsAreOnlyNearlyUsed_LeavesThemToTheCard() =>
        DashboardGlance.Attention([Provider("claude") with { ApiCredits = Api(90.9) }], Now).Should().BeEmpty();

    [TestMethod]
    public void Attention_WhenApiCreditsNotOk_AddsNothing()
    {
        var claude = Provider("claude") with { ApiCredits = new ApiCreditsInfo { State = ApiCreditsState.NoKey, PercentUsed = 99 } };

        DashboardGlance.Attention([claude], Now).Should().BeEmpty();
    }

    [TestMethod]
    public void OldReadingUtc_IsTheLastGoodReadingOnlyWhenItCouldNotBeRefreshed()
    {
        var read = Now.AddHours(-3);
        var provider = Provider("claude", Window("5-hour", 20)) with { LastSuccessfulUsageFetchUtc = read };

        DashboardGlance.OldReadingUtc(provider).Should().BeNull();
        DashboardGlance.OldReadingUtc(provider with { UsageIsStale = true }).Should().Be(read);
        DashboardGlance.OldReadingUtc(provider with { AuthRequired = true }).Should().Be(read);
        DashboardGlance.OldReadingUtc(provider with { SignInExpired = true }).Should().Be(read);
        DashboardGlance.OldReadingUtc(Provider("claude") with { UsageIsStale = true, LastSuccessfulUsageFetchUtc = read }).Should().BeNull();
        DashboardGlance.OldReadingUtc(null).Should().BeNull();
    }

    [TestMethod]
    public void IsSignedOut_WhenMissingOrExpired_IsTrue()
    {
        DashboardGlance.IsSignedOut(Provider("claude") with { AuthRequired = true }).Should().BeTrue();
        DashboardGlance.IsSignedOut(Provider("claude") with { SignInExpired = true }).Should().BeTrue();
        DashboardGlance.IsSignedOut(Provider("claude")).Should().BeFalse();
        DashboardGlance.IsSignedOut(null).Should().BeFalse();
    }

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
        DashboardGlance.WindowLabel(Provider("claude"), Window("Weekly", 1)).Should().Be("Claude weekly");

    [TestMethod]
    public void IsAllClear_WhenNothingHasReported_IsFalse()
    {
        DashboardGlance.IsAllClear(null, Now).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude")], Now).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude", Window("5-hour", 95))], Now).Should().BeFalse();
        DashboardGlance.IsAllClear([Provider("claude", Window("5-hour", 20)), Provider("codex")], Now).Should().BeTrue();
        // A forecast days out is no warning
        DashboardGlance.IsAllClear([Provider("claude", Window("Weekly", 20, pace: PaceKind.WillRunOut, minutesToLimit: 2000))], Now).Should().BeTrue();
    }

    [TestMethod]
    public void IsAllClear_WhenACardHasAWarningThatIsNotListed_IsFalse()
    {
        var fine = Provider("claude", Window("5-hour", 20));
        DashboardProvider[] warned =
        [
            fine with { OldReadingUtc = Now.AddHours(-1) },
            fine with { ServiceStatus = new ProviderStatus { Indicator = ProviderStatusIndicator.Minor } },
            fine with { ApiCredits = Api(95) },
            Provider("claude", Window("Weekly", 60, pace: PaceKind.WillRunOut, minutesToLimit: 500))
        ];

        foreach (var provider in warned)
        {
            DashboardGlance.Attention([provider], Now).Should().BeEmpty();
            DashboardGlance.IsAllClear([provider], Now).Should().BeFalse();
        }
    }

    [TestMethod]
    public void NoUsageText_WhenNoWindows_SaysSo() =>
        DashboardGlance.NoUsageText(Provider("claude")).Should().Be("No usage yet");

    [TestMethod]
    public void NoUsageText_WhenSomethingElseSaysIt_IsEmpty()
    {
        DashboardGlance.NoUsageText(Provider("claude") with { IsLoading = true }).Should().BeEmpty();
        DashboardGlance.NoUsageText(null).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude", Window("5-hour", 20))).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude") with { AuthRequired = true }).Should().BeEmpty();
        DashboardGlance.NoUsageText(Provider("claude") with { Error = "Request timed out" }).Should().BeEmpty();
    }

    [TestMethod]
    public void Attention_ListsABankedResetOnlyWhenItIsAboutToExpire()
    {
        DashboardProvider With(double minutes) => Provider("claude", Window("5-hour", 20)) with
        { BankedResets = new() { Items = [new(BankedResetKind.Full, 1, Now.AddMinutes(minutes))] } };

        var item = DashboardGlance.Attention([With(45)], Now).Single();
        (item.Name, item.State, item.ProviderId).Should().Be(("Claude full reset", new StateLabel(StateEmphasis.Chip, "Expires in 45m"), "claude"));
        DashboardGlance.Attention([With(300)], Now).Should().BeEmpty();
        DashboardGlance.Attention([With(45) with { UsageIsStale = true }], Now).Should().BeEmpty("it may be used by now");
        DashboardGlance.IsAllClear([With(300)], Now).Should().BeFalse("the card has it in amber");
        DashboardGlance.IsAllClear([With(3000)], Now).Should().BeTrue();
    }

    [TestMethod]
    public void IsAllClear_WhenAMonthlyLimitIsNearlyUsed_ReturnsFalse()
    {
        var provider = Provider("codex", Window("5-hour", 20));

        DashboardGlance.IsAllClear([provider with { SpendLimit = new() { UsedPercent = 95 } }], Now).Should().BeFalse();
        DashboardGlance.IsAllClear([provider with { SpendLimit = new() { UsedPercent = 40 } }], Now).Should().BeTrue();
    }
}
