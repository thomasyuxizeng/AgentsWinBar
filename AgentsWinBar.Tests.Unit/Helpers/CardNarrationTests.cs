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
    public void NoNumbers_SaysWhy()
    {
        CardNarration.NoNumbers(Empty).Should().Be("No usage yet");
        CardNarration.NoNumbers(Empty with { IsLoading = true }).Should().Be("Reading usage…");
        CardNarration.NoNumbers(Empty with { Error = "Timed out", IsLoading = true }).Should().Be("Couldn't load usage");
        CardNarration.NoNumbers(Empty with { Error = "401", SignInExpired = true }).Should().Be("Sign-in expired");
        CardNarration.NoNumbers(Empty with { Error = "401", AuthRequired = true }).Should().Be("Sign-in needed");
    }

    [TestMethod]
    public void IsProblem_WhenOnlyWaiting_IsFalse()
    {
        CardNarration.IsProblem(Empty).Should().BeFalse();
        CardNarration.IsProblem(Empty with { IsLoading = true }).Should().BeFalse();
        CardNarration.IsProblem(Empty with { AuthRequired = true }).Should().BeTrue();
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
            "Claude · Work. Session 62% used, resets soon. Weekly 78% used, resets soon. Fable only 41% used, resets soon");
    }

    [TestMethod]
    public void Card_WhenAWindowRunsOutFirst_SaysWhen()
    {
        var data = Empty with { Session = new UsageWindow { ReportedPercent = 75, WindowMinutes = 300, ResetAt = Now.AddMinutes(150) } };

        CardNarration.Card("Claude", data, Now).Should().EndWith(", runs out in 50m");
    }

    [TestMethod]
    public void Card_WithoutUsage_SaysWhy() =>
        CardNarration.Card("Codex", Empty with { AuthRequired = true }, Now).Should().Be("Codex. Sign-in needed");

    [TestMethod]
    public void Card_DuringAnIncident_EndsWithIt()
    {
        var data = Empty with { Session = Window(5), ServiceStatus = new() { Indicator = ProviderStatusIndicator.Major, Description = "Partial System Outage" } };
        CardNarration.Card("Codex", data, Now).Should().EndWith("resets soon. Partial System Outage");
    }
}
