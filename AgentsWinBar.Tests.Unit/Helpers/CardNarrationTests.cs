using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class CardNarrationTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly UsageData Empty = new() { Provider = "claude" };
    private static UsageWindow Window(double percent) => new() { ReportedPercent = percent, ResetIn = "Resets soon" };

    [TestMethod]
    public void NoNumbers_SaysWhatTheCornerChipLeavesOut()
    {
        CardNarration.NoNumbers(Empty).Should().Be("No usage yet");
        CardNarration.NoNumbers(Empty with { IsLoading = true }).Should().Be("Reading usage…");
        CardNarration.NoNumbers(Empty with { Error = "Timed out", IsLoading = true }).Should().Be("No answer");
        CardNarration.NoNumbers(Empty with { Error = "401", SignInExpired = true }).Should().BeEmpty();
        CardNarration.NoNumbers(Empty with { Error = "401", AuthRequired = true }).Should().BeEmpty();
    }

    [TestMethod]
    public void State_WhenAllIsWell_IsNull()
    {
        CardNarration.State(Empty with { Session = Window(5) }, Now).Should().BeNull();
        CardNarration.State(Empty with { IsLoading = true }, Now).Should().BeNull();
    }

    [TestMethod]
    public void State_SignedOutComesFirst_AndTheAgeGoesUnderIt()
    {
        var data = Empty with { Session = Window(5), SignInExpired = true, Error = "401", LastSuccessfulFetch = Now.AddHours(-19) };

        CardNarration.State(data, Now).Should().Be(new StateLabel(StateEmphasis.Critical, "Signed out"));
        CardNarration.StateDetail(data, Now).Should().Be(new StateLabel(StateEmphasis.Caution, "19h old"));
        CardNarration.StateDetail(Empty with { AuthRequired = true }, Now).Should().BeNull();
    }

    [TestMethod]
    public void State_WhenARefreshFailed_IsTheAgeOfTheNumbers_OrTheFailureWithoutAny()
    {
        var data = Empty with { Session = Window(5), Error = "HTTP 503", UsageIsStale = true, LastSuccessfulFetch = Now.AddMinutes(-47) };

        CardNarration.State(data, Now).Should().Be(new StateLabel(StateEmphasis.Caution, "47m old"));
        CardNarration.StateDetail(data, Now).Should().Be(new StateLabel(StateEmphasis.Critical, "Refresh failed"));
        CardNarration.State(Empty with { Error = "HTTP 503" }, Now)!.Text.Should().Be("Refresh failed");
    }

    [TestMethod]
    public void ProblemDetail_PrefersTheSignInMessage()
    {
        CardNarration.ProblemDetail(Empty with { Error = "401", AuthRequired = true, AuthMessage = "Run claude to sign in" }).Should().Be("Run claude to sign in");
        CardNarration.ProblemDetail(Empty with { Error = " Timed out " }).Should().Be("Timed out");
        CardNarration.ProblemDetail(Empty).Should().BeEmpty();
    }

    [TestMethod]
    public void Card_WithUsage_ReadsEveryWindow()
    {
        var data = Empty with { Session = Window(62), Weekly = Window(78), ExtraWindows = [new() { Title = "Fable only", Window = Window(41) }] };

        CardNarration.Card("Claude · Work", data, Now).Should().Be(
            "Claude · Work. 5-hour 62% used, resets soon. Weekly 78% used, resets soon. Fable only 41% used, resets soon");
    }

    [TestMethod]
    public void Card_WhenAWindowRunsOutFirst_SaysWhen()
    {
        var data = Empty with { Session = new UsageWindow { ReportedPercent = 75, WindowMinutes = 300, ResetAt = Now.AddMinutes(150) } };

        CardNarration.Card("Claude", data, Now).Should().EndWith(", runs out in 50m");
    }

    [TestMethod]
    public void Card_WithoutUsage_SaysWhy() =>
        CardNarration.Card("Codex", Empty with { AuthRequired = true }, Now).Should().Be("Codex. Signed out");

    [TestMethod]
    public void Card_DuringAnIncident_EndsWithIt()
    {
        var data = Empty with { Session = Window(5), ServiceStatus = new() { Indicator = ProviderStatusIndicator.Major, Description = "Partial System Outage" } };
        CardNarration.Card("Codex", data, Now).Should().EndWith("resets soon. Partial System Outage");
    }

    [TestMethod]
    public void Card_WithAMonthlyLimitAndBankedResets_SaysBoth()
    {
        var now = new DateTime(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);
        var data = new UsageData
        {
            Provider = "claude", FetchedAt = now, LastSuccessfulFetch = now, Session = new UsageWindow { ReportedPercent = 20 },
            SpendLimit = new() { UsedPercent = 25 }, BankedResets = new() { Items = [new(BankedResetKind.Full, 1, now.AddHours(76))] }
        };

        CardNarration.Card("Claude", data, now).Should().Be("Claude. 5-hour 20% used. Monthly spend: 25% used. Full reset 1 banked, expires in 3d 4h");
        CardNarration.Card("Claude", data with { SpendLimit = null, BankedResets = new() }, now).Should().Be("Claude. 5-hour 20% used");
    }
}
