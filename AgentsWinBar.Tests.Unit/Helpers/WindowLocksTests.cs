using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WindowLocksTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WeekEnd = Now.AddHours(51);

    private static UsageWindow Window(double used, int minutes, DateTime? reset) => new() { ReportedPercent = used, WindowMinutes = minutes, ResetAt = reset };
    private static UsageData Data(double weekly, double session = 20, DateTime? weekEnd = null, DateTime? sessionEnd = null) => new()
    {
        Provider = "claude", FetchedAt = Now, LastSuccessfulFetch = Now,
        Session = Window(session, 300, sessionEnd ?? Now.AddHours(2)), Weekly = Window(weekly, 10080, weekEnd ?? WeekEnd)
    };

    [TestMethod]
    [DataRow(100, true)]
    [DataRow(99.5, true)]
    [DataRow(99, false)]
    [DataRow(20, false)]
    public void Session_WhenTheWeekIsUsedUp_IsLockedUntilItResets(double weekly, bool locked) =>
        WindowLocks.Session(Data(weekly), Now).Should().Be(locked ? new WindowLock { UntilUtc = WeekEnd } : null);

    [TestMethod]
    public void Session_WhenUsedUpToo_WaitsForTheLaterReset()
    {
        WindowLocks.Session(Data(100, session: 100), Now)!.UntilUtc.Should().Be(WeekEnd);
        WindowLocks.Session(Data(100, session: 100, weekEnd: Now.AddHours(1), sessionEnd: Now.AddHours(3)), Now).Should().BeNull();
        WindowLocks.Session(Data(100, session: 40, weekEnd: Now.AddHours(1), sessionEnd: Now.AddHours(3)), Now)!.UntilUtc.Should().Be(Now.AddHours(1));
    }

    [TestMethod]
    public void Session_WhenTheWeekHasReset_IsNotLocked() => WindowLocks.Session(Data(100, weekEnd: Now), Now).Should().BeNull();

    [TestMethod]
    public void Session_WithoutAWeekOrItsReset_CoversBoth()
    {
        WindowLocks.Session(Data(100) with { Weekly = null }, Now).Should().BeNull();
        WindowLocks.Session(Data(100) with { Weekly = Window(100, 10080, null) }, Now).Should().Be(new WindowLock());
        WindowLocks.Session(Data(100) with { Session = Window(10, 43200, Now.AddDays(20)) }, Now).Should().BeNull("a longer window does not count towards the week");
    }

    [TestMethod]
    public void Extra_LocksOnlyTheFiveHourWindowOfTheSamePool()
    {
        ExtraUsageWindow X(string title, double used, int minutes) => new() { Key = title, Title = title, Window = Window(used, minutes, WeekEnd) };
        var (external, externalWeek) = (X("External 5-hour", 10, 300), X("External weekly", 100, 10080));
        var (spark, sparkWeek, fable) = (X("Codex Spark 5-hour", 10, 300), X("Codex Spark Weekly", 40, 10080), X("Fable", 100, 10080));
        var data = Data(20) with { ExtraWindows = [external, externalWeek, spark, sparkWeek, fable] };

        WindowLocks.Extra(data, external, Now).Should().NotBeNull();
        foreach (var free in new[] { externalWeek, spark, sparkWeek, fable }) WindowLocks.Extra(data, free, Now).Should().BeNull();
        WindowLocks.Session(data, Now).Should().BeNull();
    }

    [TestMethod]
    public void Line_WhenLocked_ShowsTheWeeksResetAndNoForecast()
    {
        var data = Data(100, session: 60);

        var line = WindowLine.For("5-hour", data.Session!, Now, locked: WindowLocks.Session(data, Now));

        (line.Percent, line.AtReset, line.Reset, line.Mark, line.Emphasis).Should().Be(("60%", "Locked", "2d 3h", PaceMark.Locked, StateEmphasis.Critical));
        (line.ForecastPercent, line.TimePercent, line.Elapsed).Should().Be((-1, -1, WindowLine.NoValue));
        line.Tip.Should().StartWith("5-hour: 60% used, locked (weekly limit used up)\nUnlocks: in 2d 3h · ").And.NotContain("At this pace");
        WindowLine.For("5-hour", data.Session!, Now, locked: new WindowLock()).Reset.Should().Be(WindowLine.NoValue);
    }

    [TestMethod]
    public void Line_WhenLockedAndTheNumberIsFromBeforeItsReset_LeavesTheNumberOut()
    {
        var data = Data(100, session: 60, sessionEnd: Now.AddHours(-1)) with { UsageIsStale = true, LastSuccessfulFetch = Now.AddHours(-4) };

        var line = WindowLine.For("5-hour", data.Session!, Now, oldReadingUtc: Now.AddHours(-4), locked: WindowLocks.Session(data, Now));

        (line.Percent, line.UsedPercent, line.AtReset, line.Reset).Should().Be((WindowLine.NoValue, 0, "Locked", "2d 3h"));
        line.Tip.Should().StartWith("5-hour: reset since the last reading, locked");
    }

    [TestMethod]
    public void Build_WhenTheWeekIsUsedUp_LocksTheDashboardsSessionToo()
    {
        var provider = DashboardSnapshotBuilder.Build(new DashboardInputs { Providers = [Data(100, session: 0)], NowUtc = Now }).Providers.Single();

        provider.Windows.Select(w => w.Lock).Should().Equal(new WindowLock { UntilUtc = WeekEnd }, null);
        var allowance = AllowanceRanking.Rank([provider], Now).Single();
        AllowanceRanking.SessionUsed(allowance).Should().Be("Locked");
        AllowanceRanking.Tip(allowance).Should().Contain("5-hour: locked, weekly limit used up");
        DashboardGlance.Attention([provider], Now).Select(i => i.Name).Should().Equal("Claude weekly");
        CardNarration.Card("Claude", Data(100), Now).Should().StartWith("Claude. 5-hour locked, weekly limit used up, unlocks in 2d 3h. Weekly 100% used");
    }
}
