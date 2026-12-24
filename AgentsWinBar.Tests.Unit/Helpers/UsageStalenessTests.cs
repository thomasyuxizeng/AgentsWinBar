using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class UsageStalenessTests
{
    private static readonly DateTime Now = new(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);

    private static UsageData Shown() => new()
    {
        Provider = "claude",
        FetchedAt = Now,
        Weekly = new UsageWindow { ReportedPercent = 80, WindowMinutes = 10080, ResetAt = Now.AddDays(2) }
    };

    // IsOld

    [TestMethod]
    public void IsOld_WhenNull_IsFalse() => UsageStaleness.IsOld(null).Should().BeFalse();

    [TestMethod]
    public void IsOld_WhenFresh_IsFalse() => UsageStaleness.IsOld(Shown()).Should().BeFalse();

    [TestMethod]
    public void IsOld_WhenUsageIsStale_IsTrue() => UsageStaleness.IsOld(Shown() with { UsageIsStale = true }).Should().BeTrue();

    [TestMethod]
    public void IsOld_WhenAuthRequiredWithNumbers_IsTrue() => UsageStaleness.IsOld(Shown() with { AuthRequired = true }).Should().BeTrue();

    [TestMethod]
    public void IsOld_WhenSignInExpiredWithNumbers_IsTrue() => UsageStaleness.IsOld(Shown() with { SignInExpired = true }).Should().BeTrue();

    [TestMethod]
    public void IsOld_WhenStatusOrCostIsStaleButUsageIsNot_IsFalse() =>
        UsageStaleness.IsOld(Shown() with { StatusIsStale = true, Cost = new CostData { IsStale = true } }).Should().BeFalse();

    [TestMethod]
    public void IsOld_WhenOnlyAnErrorWithNumbers_IsFalse() =>
        UsageStaleness.IsOld(Shown() with { Error = "boom" }).Should().BeFalse();

    [TestMethod]
    public void IsOld_WhenNoNumbersAreShown_IsFalse()
    {
        var empty = new UsageData { Provider = "claude", UsageIsStale = true, AuthRequired = true, SignInExpired = true };
        UsageStaleness.IsOld(empty).Should().BeFalse();
        UsageStaleness.IsOld(empty with { Credits = new CreditsInfo { Limit = 10 } }).Should().BeFalse();
    }

    [TestMethod]
    public void IsOld_WhenOnlyAnExtraWindowIsShown_IsTrue() =>
        UsageStaleness.IsOld(new UsageData
        {
            Provider = "gemini",
            UsageIsStale = true,
            ExtraWindows = [new ExtraUsageWindow { Key = "x", Title = "X", Window = new UsageWindow { ReportedPercent = 5 } }]
        }).Should().BeTrue();

    [TestMethod]
    public void IsOld_WhenRestoredAndAwaitingFirstRefresh_IsFalse() =>
        UsageStaleness.IsOld(Shown() with { UsageIsStale = true, UsageAwaitsFirstRefresh = true }).Should().BeFalse();

    [TestMethod]
    public void IsOld_WhenAwaitingFirstRefreshIsCleared_IsTrue() =>
        UsageStaleness.IsOld(Shown() with { UsageIsStale = true, UsageAwaitsFirstRefresh = false }).Should().BeTrue();

    [TestMethod]
    public void IsOld_WhileLoading_StillFollowsTheReading() =>
        UsageStaleness.IsOld(Shown() with { UsageIsStale = true, IsLoading = true }).Should().BeTrue();

    // Reason

    [TestMethod]
    public void Reason_WhenAuthRequired_IsSignInNeeded() =>
        UsageStaleness.Reason(Shown() with { AuthRequired = true, SignInExpired = true, Error = "x" }).Should().Be("sign-in needed");

    [TestMethod]
    public void Reason_WhenSignInExpired_IsSignInExpired() =>
        UsageStaleness.Reason(Shown() with { SignInExpired = true, Error = "x" }).Should().Be("sign-in expired");

    [TestMethod]
    public void Reason_WhenOnlyAnError_IsRefreshFailed() =>
        UsageStaleness.Reason(Shown() with { Error = "x" }).Should().Be("refresh failed");

    [TestMethod]
    public void Reason_WhenNothingKnown_IsEmpty()
    {
        UsageStaleness.Reason(Shown() with { UsageIsStale = true }).Should().BeEmpty();
        UsageStaleness.Reason(null).Should().BeEmpty();
    }

    // Caption

    [TestMethod]
    public void Caption_WhenFresh_IsEmpty() => UsageStaleness.Caption(Shown(), Now).Should().BeEmpty();

    [TestMethod]
    public void Caption_WhenStaleWithoutReason_IsTheStaleCaptionAlone()
    {
        var data = Shown() with { UsageIsStale = true, LastSuccessfulFetch = Now.AddHours(-19) };
        UsageStaleness.Caption(data, Now).Should().Be("Stale · last updated 19h ago");
    }

    [TestMethod]
    public void Caption_WhenSignInExpired_AppendsTheReason()
    {
        var data = Shown() with { UsageIsStale = true, SignInExpired = true, LastSuccessfulFetch = Now.AddHours(-19) };
        UsageStaleness.Caption(data, Now).Should().Be("Stale · last updated 19h ago · sign-in expired");
    }

    [TestMethod]
    public void Caption_WhenSignedOut_SaysSignInNeeded()
    {
        var data = Shown() with { AuthRequired = true, LastSuccessfulFetch = Now.AddMinutes(-12) };
        UsageStaleness.Caption(data, Now).Should().Be("Stale · last updated 12m ago · sign-in needed");
    }

    [TestMethod]
    public void Caption_WhenFetchFailed_SaysRefreshFailed()
    {
        var data = Shown() with { UsageIsStale = true, Error = "HTTP 500", LastSuccessfulFetch = Now.AddDays(-2) };
        UsageStaleness.Caption(data, Now).Should().Be("Stale · last updated 2d ago · refresh failed");
    }

    [TestMethod]
    public void Caption_WhenNoSuccessTimeIsKnown_CountsFromTheFetch()
    {
        var data = Shown() with { UsageIsStale = true, FetchedAt = Now.AddHours(-3), LastSuccessfulFetch = null };
        UsageStaleness.Caption(data, Now).Should().Be("Stale · last updated 3h ago");
    }

    [TestMethod]
    public void Caption_WhenAwaitingFirstRefresh_IsEmpty() =>
        UsageStaleness.Caption(Shown() with { UsageIsStale = true, UsageAwaitsFirstRefresh = true }, Now).Should().BeEmpty();

    // Tooltip

    [TestMethod]
    public void Tooltip_WhenFresh_IsEmpty() => UsageStaleness.Tooltip(Shown(), Now).Should().BeEmpty();

    [TestMethod]
    public void Tooltip_WhenSignInExpired_ExplainsTheRenewal() =>
        UsageStaleness.Tooltip(Shown() with { SignInExpired = true }, Now).Should().Contain("saved sign-in has expired");

    [TestMethod]
    public void Tooltip_WhenSignedOutWithMessage_UsesTheMessage() =>
        UsageStaleness.Tooltip(Shown() with { AuthRequired = true, AuthMessage = "Run claude to sign in" }, Now)
            .Should().StartWith("Run claude to sign in");

    [TestMethod]
    public void Tooltip_WhenSignedOutWithoutMessage_AsksToSignIn() =>
        UsageStaleness.Tooltip(Shown() with { AuthRequired = true }, Now).Should().StartWith("Sign in again");

    [TestMethod]
    public void Tooltip_WhenFetchFailed_ShowsOnlyTheFirstLineOfTheError() =>
        UsageStaleness.Tooltip(Shown() with { UsageIsStale = true, Error = "HTTP 500\nstack line" }, Now)
            .Should().Contain("HTTP 500").And.NotContain("stack line");

    [TestMethod]
    public void Tooltip_WhenErrorIsVeryLong_IsCut()
    {
        var text = UsageStaleness.Tooltip(Shown() with { UsageIsStale = true, Error = new string('x', 1000) }, Now);
        text.Length.Should().BeLessThan(400);
        text.Should().Contain("…");
    }

    [TestMethod]
    public void Tooltip_WhenStaleWithoutReason_SaysNoNewNumbersCame() =>
        UsageStaleness.Tooltip(Shown() with { UsageIsStale = true }, Now).Should().Contain("did not return new numbers");

    [TestMethod]
    public void OldReadingUtc_IsTheLastGoodReadingOnlyWhileOldNumbersAreShown()
    {
        var read = Now.AddHours(-19);
        var data = Shown() with { LastSuccessfulFetch = read };
        UsageStaleness.OldReadingUtc(data).Should().BeNull();
        UsageStaleness.OldReadingUtc(data with { UsageIsStale = true }).Should().Be(read);
        UsageStaleness.OldReadingUtc(data with { SignInExpired = true }).Should().Be(read);
        UsageStaleness.OldReadingUtc(null).Should().BeNull();
    }

    [TestMethod]
    public void IsSignedOut_WhenMissingOrExpired_IsTrue()
    {
        UsageStaleness.IsSignedOut(Shown() with { AuthRequired = true }).Should().BeTrue();
        UsageStaleness.IsSignedOut(Shown() with { SignInExpired = true }).Should().BeTrue();
        UsageStaleness.IsSignedOut(Shown()).Should().BeFalse();
        UsageStaleness.IsSignedOut(null).Should().BeFalse();
    }
}
