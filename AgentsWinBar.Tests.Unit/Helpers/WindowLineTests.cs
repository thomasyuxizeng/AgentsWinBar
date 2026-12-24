using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WindowLineTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A five-hour window with <paramref name="minutesLeft"/> to go.</summary>
    private static UsageWindow Session(double used, double minutesLeft) =>
        new() { ReportedPercent = used, WindowMinutes = 300, ResetAt = Now.AddMinutes(minutesLeft) };

    [TestMethod]
    public void For_WhenOnTrack_ShowsWhereItIsHeading()
    {
        var line = WindowLine.For("Session", Session(40, 150), Now);

        line.Should().BeEquivalentTo(new { Title = "Session", Percent = "40%", Reset = "2h 30m", Mark = PaceMark.Heading, Pace = "→ 80%" });
        line.HeadingPercent.Should().BeApproximately(80, 0.01);
    }

    [TestMethod]
    public void For_WhenItRunsOutFirst_MarksWhen()
    {
        var line = WindowLine.For("Session", Session(75, 150), Now);

        line.Mark.Should().Be(PaceMark.RunsOut);
        line.Pace.Should().Be("Out in 50m");
        line.HeadingPercent.Should().Be(-1);
        line.Tip.Should().Contain("Pace: out in 50m, 1h 40m before the reset");
    }

    [TestMethod]
    public void For_WhenAtTheLimit_SaysOnlyThat()
    {
        var line = WindowLine.For("Session", Session(100, 150), Now, "Reset early 2h ago · 79% to 3%");

        line.Mark.Should().Be(PaceMark.AtLimit);
        line.Pace.Should().Be("At limit");
        line.Tip.Should().NotContain("Pace:").And.Contain("Reset early 2h ago");
    }

    [TestMethod]
    public void For_WhenResetEarly_MarksItAndKeepsTheHeadingOnTheBar()
    {
        var line = WindowLine.For("Session", Session(40, 150), Now, "Reset early 2h ago · 79% to 3%");

        line.Mark.Should().Be(PaceMark.ResetEarly);
        line.Pace.Should().Be("Reset early");
        line.HeadingPercent.Should().BeApproximately(80, 0.01);
        line.Tip.Should().EndWith("Reset early 2h ago · 79% to 3%");
    }

    [TestMethod]
    public void For_Tip_HasOneLabelledFactALine()
    {
        var reset = WindowLine.When(Now.AddMinutes(150), TimeZoneInfo.Local);

        WindowLine.For("Session", Session(40, 150), Now).Tip.Split('\n').Should().Equal(
            "Session: 40% used", $"Resets: in 2h 30m · {reset}", "Pace: about 80% used at the reset", "Time: 50% of 5h gone");
    }

    [TestMethod]
    public void For_WithoutCountdown_LeavesOutTheTimeToGo()
    {
        // The strip compares tips to decide on a redraw: a minute passing must not change one
        var tip = WindowLine.For("Session", Session(40, 150), Now, countdown: false).Tip;

        tip.Should().NotContain("in 2h 30m").And.Contain("Resets: ");
    }

    [TestMethod]
    [DataRow("Resets in 2h", "2h")]
    [DataRow("resets Oct 2, 1pm", "Oct 2, 1pm")]
    [DataRow("tomorrow", "tomorrow")]
    [DataRow(null, "")]
    public void For_WithoutAResetTime_KeepsTheProvidersWordsWithoutTheVerb(string? words, string expected)
    {
        var line = WindowLine.For("Weekly", new UsageWindow { ReportedPercent = 10, ResetIn = words }, Now);

        line.Reset.Should().Be(expected);
        line.Mark.Should().Be(PaceMark.None);
    }

    [TestMethod]
    public void For_DashboardWindow_SaysWhenItLastMoved()
    {
        var window = new DashboardWindow { Title = "Weekly", UsedPercent = 52, WindowMinutes = 10080, LastChangedAtUtc = Now.AddMinutes(-9) };

        WindowLine.For(window, Now).Tip.Should().Be("Weekly: 52% used\nWindow: 7d\nLast change: 9m ago");
    }

    [TestMethod]
    [DataRow(300, "5h")]
    [DataRow(10080, "7d")]
    [DataRow(1440, "1d")]
    [DataRow(90, "90m")]
    public void Length_UsesTheLargestWholeUnit(int minutes, string expected) => WindowLine.Length(minutes).Should().Be(expected);

    [TestMethod]
    public void ResetIn_CoversUnknownAndDue()
    {
        WindowLine.ResetIn(null, Now).Should().BeNull();
        WindowLine.ResetIn(Now.AddMinutes(-1), Now).Should().Be("now");
        WindowLine.ResetIn(Now.AddHours(51), Now).Should().Be("2d 3h");
    }

    [TestMethod]
    public void When_UsesTheGivenZone() =>
        WindowLine.When(new DateTime(2026, 12, 26, 20, 22, 0, DateTimeKind.Utc), TimeZoneInfo.CreateCustomTimeZone("KST", TimeSpan.FromHours(9), "KST", "KST"))
            .Should().StartWith("Sun 27 Dec, 5:22");
}
