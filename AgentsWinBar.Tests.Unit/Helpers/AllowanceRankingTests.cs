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

    private static DashboardWindow Session(double used, double hoursLeft = 2.5) => Window("Session", DashboardWindowKind.Session, used, hoursLeft, 300);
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
    // 82% of the week gone: 55% used leaves a third unused, 78% is on pace, 88% runs out
    [DataRow(55, 30, AllowancePace.Spare)]
    [DataRow(78, 30, AllowancePace.Steady)]
    [DataRow(88, 30, AllowancePace.Fast)]
    // Just ahead of the clock is no trend
    [DataRow(12, 151, AllowancePace.Steady)]
    // Nothing used yet, or the week only just began
    [DataRow(0, 30, AllowancePace.Unknown)]
    [DataRow(1, 167, AllowancePace.Unknown)]
    public void Rank_ComparesUseWithTheTimePassed(double used, double hoursLeft, AllowancePace expected) =>
        Rank(Provider("claude", Weekly(used, hoursLeft))).Single().Pace.Should().Be(expected);

    [TestMethod]
    public void Rank_WhenTheWindowHasNotStarted_RanksAfterThoseThatRunDown()
    {
        var unused = Weekly(0, 0) with { ResetsAtUtc = null, Pace = new PaceProjection(PaceKind.Unknown), ElapsedPercent = null };

        var ranked = Rank(Provider("untouched", unused), Provider("running", Weekly(89, 100)));

        ranked.Select(a => a.ProviderId).Should().Equal("running", "untouched");
        ranked[1].PerHour.Should().BeNull();
        AllowanceRanking.NoteText(ranked[1], Now).Should().Be("Not used yet");
        AllowanceRanking.ResetsText(ranked[1], Now).Should().Be("—");
        AllowanceRanking.BudgetText(ranked[1]).Should().BeEmpty();
    }

    [TestMethod]
    public void BudgetText_SaysHowMuchADayFinishesIt()
    {
        AllowanceRanking.BudgetText(Rank(Provider("a", Weekly(55, 30))).Single()).Should().Be("36%/day");
        // Under a day to go there is no daily amount
        AllowanceRanking.BudgetText(Rank(Provider("a", Weekly(55, 10))).Single()).Should().Be("all");
        AllowanceRanking.BudgetText(Rank(Provider("a", Weekly(98, 150))).Single()).Should().Be("<1%/day");
        AllowanceRanking.BudgetText(Rank(Provider("a", Weekly(100, 50))).Single()).Should().BeEmpty();
    }

    [TestMethod]
    public void LeftText_RoundsDownSoRoomIsNeverOverstated() =>
        AllowanceRanking.LeftText(Rank(Provider("a", Weekly(61.1, 50))).Single()).Should().Be("38%");

    [TestMethod]
    public void NoteText_SaysWhatHoldsItBackOrWhereItIsHeading()
    {
        string Note(params DashboardWindow[] windows) => AllowanceRanking.NoteText(Rank(Provider("a", windows)).Single(), Now);

        Note(Session(100, 2.5), Weekly(20, 50)).Should().Be("Session at its limit, back in 2h 30m");
        Note(Session(96.4, 2.5), Weekly(20, 50)).Should().Be("Session 96% used, back in 2h 30m");
        Note(Session(10), Weekly(100, 50)).Should().Be("At its limit until the reset");
        Note(Session(10), Weekly(93, 50)).Should().Be("Nearly used up");
        Note(Session(10), Weekly(55, 30)).Should().Be("33% would go unused");
        Note(Session(10), Weekly(78, 30)).Should().Be("On pace");
        Note(Session(10), Weekly(78, 52)).Should().StartWith("Runs out in 1d ");
    }

    [TestMethod]
    public void NoteText_WhenTheReadingIsOld_SaysSo()
    {
        var allowance = Rank(Provider("a", Weekly(78, 30)) with { UsageIsStale = true }).Single();

        allowance.IsStale.Should().BeTrue();
        AllowanceRanking.NoteText(allowance, Now).Should().Be("On pace · stale");
    }

    [TestMethod]
    public void Mark_ChipsWhatHoldsItBackAndSaysWhenItIsBack()
    {
        AllowanceRanking.Mark(Rank(Provider("a", Session(100, 2.5), Weekly(10, 40))).Single(), Now).Should().Be((PaceMark.AtLimit, "Session 100%", "↻ 2h 30m"));
        AllowanceRanking.Mark(Rank(Provider("a", Session(96.7, 1.5), Weekly(10, 40))).Single(), Now).Should().Be((PaceMark.AtLimit, "Session 96%", "↻ 1h 30m"));
        AllowanceRanking.Mark(Rank(Provider("a", Session(10), Weekly(100, 40))).Single(), Now).Should().Be((PaceMark.AtLimit, "At limit", ""));
        AllowanceRanking.Mark(Rank(Provider("a", Session(10), Weekly(93, 40))).Single(), Now).Should().Be((PaceMark.AtLimit, "Nearly out", ""));
    }

    [TestMethod]
    public void Mark_ForAnOpenAllowance_IsItsPace()
    {
        // Half the week gone
        AllowanceRanking.Mark(Rank(Provider("a", Weekly(75, 84))).Single(), Now).Should().Be((PaceMark.RunsOut, "Out in 1d 4h", ""));
        AllowanceRanking.Mark(Rank(Provider("a", Weekly(30, 84))).Single(), Now).Should().Be((PaceMark.None, "", "40% spare"));
        AllowanceRanking.Mark(Rank(Provider("a", Weekly(48, 84))).Single(), Now).Should().Be((PaceMark.None, "", "On pace"));
        AllowanceRanking.Mark(Rank(Provider("a", Weekly(0, 167.9))).Single(), Now).Should().Be((PaceMark.None, "", ""));
    }
}
