using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class AllowanceRankingTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private const int Week = 10080;

    private static DashboardWindow Window(string title, DashboardWindowKind kind, double used, double hoursLeft, int minutes, bool known = true) => new()
    {
        Key = title.ToLowerInvariant(), Title = title, Kind = kind, UsedPercent = used, UsedPercentKnown = known, WindowMinutes = minutes,
        ResetsAtUtc = Now.AddHours(hoursLeft), ElapsedPercent = ResetTimeFormatter.ElapsedPercent(Now.AddHours(hoursLeft), minutes, Now),
        Accent = kind == DashboardWindowKind.Extra ? WindowAccents.FromTitle(title) : WindowAccent.None,
        Pace = known ? PaceCalculator.Project(used, minutes, Now.AddHours(hoursLeft), Now) : new PaceProjection(PaceKind.Unknown)
    };

    private static DashboardWindow Session(double used, double hoursLeft = 2.5) => Window("5-hour", DashboardWindowKind.Session, used, hoursLeft, 300);
    private static DashboardWindow Weekly(double used, double hoursLeft) => Window("Weekly", DashboardWindowKind.Weekly, used, hoursLeft, Week);
    private static DashboardProvider Provider(string id, params DashboardWindow[] windows) => new() { Id = id, DisplayName = id, Windows = windows };
    private static IReadOnlyList<Allowance> Rank(params DashboardProvider[] providers) => AllowanceRanking.Rank(providers, Now);

    [TestMethod]
    public void Rank_PutsTheAllowanceThatWouldBeLostSoonestFirst_NotTheFullestOne()
    {
        // 45% that expires in 30 hours has to be used faster than 91% that lasts almost six days
        var ranked = Rank(Provider("gemini:extra", Session(5), Weekly(9, 140)), Provider("gemini", Session(18), Weekly(55, 30)));

        ranked.Select(a => a.ProviderId).Should().Equal("gemini", "gemini:extra");
        ranked[0].LeftPercent.Should().BeApproximately(45, 1e-9);
        ranked[0].PerDay.Should().BeApproximately(36, 1e-9);
    }

    [TestMethod]
    public void Rank_PutsHeldAllowancesLast_InTheOrderTheyComeBack()
    {
        var ranked = Rank(
            Provider("full-week", Session(10), Weekly(100, 40)),
            Provider("full-session", Session(96, 1), Weekly(10, 40)),
            Provider("open", Session(10), Weekly(80, 100)),
            Provider("full-session-later", Session(95, 3), Weekly(10, 40)));

        ranked.Select(a => a.ProviderId).Should().Equal("open", "full-session", "full-session-later", "full-week");
        ranked.Select(a => a.State).Should().Equal(AllowanceState.Open, AllowanceState.NearlyOut, AllowanceState.NearlyOut, AllowanceState.AtLimit);
    }

    [TestMethod]
    public void Rank_WhenSeveralWindowsAreUsedUp_TheLastToResetHoldsItBack()
    {
        var allowance = Rank(Provider("claude", Session(100, 1), Weekly(100, 50))).Single();

        allowance.Holding!.Title.Should().Be("Weekly");
        allowance.HoldingIsBudget.Should().BeTrue();
    }

    [TestMethod]
    public void Rank_GivesTheExternalPoolItsOwnAllowance()
    {
        var ranked = Rank(Provider("Gemini", Session(18), Weekly(55, 30),
            Window("External 5h", DashboardWindowKind.Extra, 34, 2.5, 300), Window("External 7d", DashboardWindowKind.Extra, 100, 30, Week)));

        ranked.Select(a => (a.Name, a.State)).Should().Equal(("Gemini", AllowanceState.Open), ("Gemini External", AllowanceState.AtLimit));
        ranked[0].LeftPercent.Should().BeApproximately(45, 1e-9);
    }

    [TestMethod]
    public void Rank_AModelsOwnWindow_DoesNotHoldTheAccountBack()
    {
        var allowance = Rank(Provider("claude", Session(10), Weekly(40, 80), Window("Fable only", DashboardWindowKind.Extra, 100, 80, Week))).Single();

        allowance.State.Should().Be(AllowanceState.Open);
        allowance.LeftPercent.Should().BeApproximately(60, 1e-9);
    }

    [TestMethod]
    public void Rank_LeavesOutSignedOutAccountsAndUnknownPercentages()
    {
        Rank(Provider("claude", Session(10), Weekly(10, 80)) with { AuthRequired = true },
            Provider("codex", Window("Session", DashboardWindowKind.Session, 0, 2, 300, known: false))).Should().BeEmpty();
        AllowanceRanking.Rank(null, Now).Should().BeEmpty();
    }

    [TestMethod]
    // 82% of the week gone: 55% used leaves a third over, 78% a little, 88% runs out first
    [DataRow(55, 30, "33%")]
    [DataRow(78, 30, "5%")]
    [DataRow(88, 30, "0%")]
    [DataRow(100, 30, "0%")]
    // Nothing used yet, or the week only just began: no forecast
    [DataRow(0, 30, "—")]
    [DataRow(1, 167, "—")]
    public void Unused_IsWhatTheForecastLeavesOver(double used, double hoursLeft, string expected) =>
        AllowanceRanking.Unused(Rank(Provider("claude", Weekly(used, hoursLeft))).Single()).Should().Be(expected);

    [TestMethod]
    public void Rank_WhenTheWindowHasNotStarted_RanksAfterThoseThatRunDown()
    {
        var unused = Weekly(0, 0) with { ResetsAtUtc = null, Pace = new PaceProjection(PaceKind.Unknown), ElapsedPercent = null };

        var ranked = Rank(Provider("untouched", unused), Provider("running", Weekly(89, 100)));

        ranked.Select(a => a.ProviderId).Should().Equal("running", "untouched");
        ranked[1].PerHour.Should().BeNull();
        ranked[1].Line.Reset.Should().Be("—");
        AllowanceRanking.LeftPerDay(ranked[1]).Should().Be("—");
        AllowanceRanking.Unused(ranked[1]).Should().Be("—");
    }

    [TestMethod]
    public void Rank_PutsOldReadingsLast_AndNeverPointsAtThem()
    {
        var old = Provider("old", Weekly(20, 30)) with { UsageIsStale = true, LastSuccessfulUsageFetchUtc = Now.AddHours(-26) };

        var ranked = Rank(old, Provider("full", Weekly(100, 40)), Provider("open", Weekly(50, 100)));

        ranked.Select(a => a.ProviderId).Should().Equal("open", "full", "old");
        ranked.Select(AllowanceRanking.CanUseNext).Should().Equal(true, false, false);
        ranked[2].OldReadingUtc.Should().NotBeNull();
        AllowanceRanking.LeftPerDay(ranked[2]).Should().Be("—");
        AllowanceRanking.Unused(ranked[2]).Should().Be("—");
    }

    [TestMethod]
    public void Rank_WhenTheBudgetIsNotAWeek_TheNameSaysWhichWindowItIs()
    {
        Rank(Provider("codex", Session(20))).Single().Name.Should().Be("codex 5-hour");
        Rank(Provider("codex", Session(20), Weekly(30, 50))).Single().Name.Should().Be("codex");
    }

    [TestMethod]
    public void LeftPerDay_IsTheShareOfEachDayUntilTheReset()
    {
        AllowanceRanking.LeftPerDay(Rank(Provider("a", Weekly(55, 30))).Single()).Should().Be("36%");
        // On the last day it is all that is left
        AllowanceRanking.LeftPerDay(Rank(Provider("a", Weekly(55, 10))).Single()).Should().Be("45%");
        AllowanceRanking.LeftPerDay(Rank(Provider("a", Weekly(98, 150))).Single()).Should().Be("<1%");
        AllowanceRanking.LeftPerDay(Rank(Provider("a", Weekly(100, 50))).Single()).Should().Be("0%");
    }

    [TestMethod]
    public void Rank_AnAccountWhoseSessionRunsOutSoon_IsNotTheOneToUseNext()
    {
        // The first is lost sooner, but its 5-hour window (89%, 32 minutes to go) will not last the work sent to it
        var ranked = Rank(Provider("claude", Session(89, 0.68), Weekly(20, 30)), Provider("codex", Session(10), Weekly(20, 100)));

        ranked.Select(a => a.ProviderId).Should().Equal("codex", "claude");
        ranked[1].State.Should().Be(AllowanceState.NearlyOut);
        ranked.Select(AllowanceRanking.CanUseNext).Should().Equal(true, false);
        // Out before the reset, but not soon
        Rank(Provider("claude", Session(60, 2.5), Weekly(20, 30))).Single().State.Should().Be(AllowanceState.Open);
    }

    [TestMethod]
    public void Session_IsTheAccountsFiveHourWindow()
    {
        Rank(Provider("a", Session(89, 0.68), Weekly(20, 30))).Single().Session!.Percent.Should().Be("89%");
        Rank(Provider("a", Weekly(20, 30))).Single().Session.Should().BeNull();
        var only = Rank(Provider("a", Session(20))).Single();
        only.Session.Should().BeSameAs(only.Line);
    }

    [TestMethod]
    public void Tip_HasEveryColumnInWords()
    {
        var tip = AllowanceRanking.Tip(Rank(Provider("a", Session(100, 2.5), Weekly(55, 30))).Single());

        tip.Should().StartWith("a: Weekly: 55% used");
        tip.Should().Contain("Left per day until the reset: 36%").And.Contain("Unused at the reset at this pace: 33%").And.EndWith("5-hour: 100% used, back in 2h 30m");
    }

    [TestMethod]
    public void Tip_SaysWhatTheSessionDoesToTheAccount()
    {
        string LastLine(params DashboardWindow[] windows) => AllowanceRanking.Tip(Rank(Provider("a", windows)).Single()).Split('\n')[^1];

        // Half the session gone and 96% used: 6 minutes to go
        LastLine(Session(96, 2.5), Weekly(20, 50)).Should().Be("5-hour: 96% used, out in 6m");
        LastLine(Session(10), Weekly(20, 50)).Should().Be("5-hour: 10% used");
        // Not twice when it is the row's own window
        AllowanceRanking.Tip(Rank(Provider("a", Session(20))).Single()).Split('\n').Count(l => l.Contains("20% used")).Should().Be(1);
    }
}
