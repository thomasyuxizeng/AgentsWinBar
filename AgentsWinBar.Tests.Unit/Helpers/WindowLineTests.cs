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
        var line = WindowLine.For("5-hour", Session(40, 150), Now);

        line.Should().BeEquivalentTo(new { Title = "5-hour", Percent = "40%", Reset = "2h 30m", Mark = PaceMark.Forecast, AtReset = "80%", Elapsed = "50%" });
        line.ForecastPercent.Should().Be(80);
    }

    [TestMethod]
    public void For_WhenItRunsOutFirst_MarksWhen()
    {
        var line = WindowLine.For("5-hour", Session(75, 150), Now);

        line.Mark.Should().Be(PaceMark.RunsOut);
        line.AtReset.Should().Be("Out in 50m");
        line.ForecastPercent.Should().Be(100);
        line.RunsOut.Should().BeTrue();
        line.Tip.Should().Contain("At this pace: out in 50m, 1h 40m before the reset");
    }

    [TestMethod]
    [DataRow(75, 150, 66.7)]
    [DataRow(40, 150, -1)]
    [DataRow(100, 150, -1)]
    [DataRow(10, 299, -1)]
    public void For_LimitPercent_IsWhenTheLimitComesInTheWindow(double used, double minutesLeft, double expected) =>
        WindowLine.For("5-hour", Session(used, minutesLeft), Now).LimitPercent.Should().Be(expected);

    [TestMethod]
    public void For_WhenAtTheLimit_SaysOnlyThat()
    {
        var line = WindowLine.For("5-hour", Session(100, 150), Now, "Reset early 2h ago · 79% to 3%");

        line.Mark.Should().Be(PaceMark.AtLimit);
        line.AtReset.Should().Be("At limit");
        line.Tip.Should().NotContain("At this pace:").And.Contain("Reset early 2h ago");
    }

    [TestMethod]
    public void For_WhenResetEarly_SaysSoBesideTheForecast()
    {
        var line = WindowLine.For("5-hour", Session(40, 150), Now, "Reset early 2h ago · 79% to 3%");

        line.ResetEarly.Should().BeTrue();
        line.AtReset.Should().Be("80%");
        line.ForecastPercent.Should().Be(80);
        line.Tip.Should().EndWith("Reset early 2h ago · 79% to 3%");
    }

    [TestMethod]
    public void For_Tip_HasOneLabelledFactALine()
    {
        var reset = WindowLine.When(Now.AddMinutes(150), TimeZoneInfo.Local);

        WindowLine.For("5-hour", Session(40, 150), Now).Tip.Split('\n').Should().Equal(
            "5-hour: 40% used", $"Resets: in 2h 30m · {reset}", "At this pace: about 80% used at the reset", "Time: 50% of 5h gone");
    }

    [TestMethod]
    [DataRow(40, "Forecast at reset: 80%")]
    [DataRow(75, "Out in 50m: locked out for the last 1h 40m")]
    public void For_BarTip_NamesTheForecastMarker(double used, string expected)
    {
        var line = WindowLine.For("5-hour", Session(used, 150), Now);

        line.BarTip.Split('\n').Should().Contain(expected).And.HaveCount(4);
        line.BarTip.Should().NotContain("At this pace:");
        line.Tip.Should().Contain("At this pace:").And.NotContain("Forecast at reset:");
    }

    [TestMethod]
    public void For_BarTip_WithoutAForecast_IsTheTip()
    {
        foreach (var line in new[]
        {
            WindowLine.For("5-hour", Session(100, 150), Now), WindowLine.For("5-hour", Session(0, 150), Now),
            WindowLine.For("5-hour", Session(75, 150), Now, oldReadingUtc: Now.AddMinutes(-47)),
            WindowLine.For("5-hour", Session(96, -10), Now, oldReadingUtc: Now.AddMinutes(-60))
        })
        {
            line.ForecastPercent.Should().Be(-1);
            line.BarTip.Should().Be(line.Tip);
        }
    }

    [TestMethod]
    public void For_TimePercent_IsTheShareOfTheWindowGone()
    {
        WindowLine.For("5-hour", Session(40, 100), Now).TimePercent.Should().Be(66.7);
        WindowLine.For("5-hour", Session(40, 150), Now, oldReadingUtc: Now.AddMinutes(-47)).TimePercent.Should().Be(50);
        WindowLine.For("Weekly", new UsageWindow { ReportedPercent = 10 }, Now).TimePercent.Should().Be(-1);
        WindowLine.For("5-hour", Session(96, -10), Now, oldReadingUtc: Now.AddMinutes(-60)).TimePercent.Should().Be(-1);
    }

    [TestMethod]
    public void For_WithoutCountdown_LeavesOutTheTimeToGo()
    {
        // The strip compares tips to decide on a redraw: a minute passing must not change one
        var tip = WindowLine.For("5-hour", Session(40, 150), Now, countdown: false).Tip;

        tip.Should().NotContain("in 2h 30m").And.Contain("Resets: ");
    }

    [TestMethod]
    [DataRow("Resets in 2h", "2h")]
    [DataRow("resets Oct 2, 1pm", "Oct 2, 1pm")]
    [DataRow("tomorrow", "tomorrow")]
    [DataRow(null, "—")]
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
    public void For_AnOldReading_KeepsTheNumberWithoutAForecast()
    {
        var line = WindowLine.For("5-hour", Session(75, 150), Now, oldReadingUtc: Now.AddMinutes(-47));

        line.Should().BeEquivalentTo(new { Percent = "75%", Mark = PaceMark.None, AtReset = "—", ForecastPercent = -1d });
        line.Tip.Should().Contain("Read: 47m ago").And.NotContain("At this pace:");
    }

    [TestMethod]
    [DataRow(-10, 60)]   // the reset has passed
    [DataRow(290, 60)]   // the window only began after the reading
    public void For_AnOldReadingFromBeforeTheReset_ShowsNoNumbers(double minutesLeft, double readMinutesAgo)
    {
        var line = WindowLine.For("5-hour", Session(96, minutesLeft), Now, oldReadingUtc: Now.AddMinutes(-readMinutesAgo));

        line.Should().BeEquivalentTo(new { Percent = "—", Reset = "—", AtReset = "—", UsedPercent = 0d, ForecastPercent = -1d });
        line.Tip.Should().Contain("Before that: 96% used");
    }

    [TestMethod]
    public void IsFromBeforeReset_NeedsAnOldReadingAndAKnownReset()
    {
        WindowLine.IsFromBeforeReset(Now.AddMinutes(-10), 300, Now, null).Should().BeFalse();
        WindowLine.IsFromBeforeReset(null, 300, Now, Now.AddHours(-9)).Should().BeFalse();
        WindowLine.IsFromBeforeReset(Now.AddMinutes(150), 300, Now, Now.AddMinutes(-60)).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("Weekly", false)]
    [DataRow("Fable", true)]
    [DataRow("External weekly", true)]
    public void For_KnowsWhichWindowsKeepTheirColour(string title, bool expected) =>
        WindowAccents.KeepsColour(WindowLine.For(title, Session(10, 150), Now).Accent).Should().Be(expected);

    [TestMethod]
    public void For_ApiCredits_IsAWindowOverTheBillingCycle()
    {
        var credits = new ApiCreditsInfo
        {
            State = ApiCreditsState.Ok, PercentUsed = 40, CycleStart = new DateOnly(2026, 12, 5), CycleEnd = new DateOnly(2027, 1, 5), FetchedAtUtc = Now.AddHours(-6)
        };

        var line = WindowLine.For(credits, Now);
        line.Should().BeEquivalentTo(new { Percent = "40%", Reset = "11d 12h", Mark = PaceMark.Forecast, AtReset = "64%", Accent = WindowAccent.None });
        WindowLine.For(credits with { IsStale = true }, Now).AtReset.Should().Be("—");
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

    [TestMethod]
    public void For_SpendLimit_IsARowWithItsAmounts()
    {
        var now = new DateTime(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);
        var spend = WindowLine.For(new SpendLimit { UsedPercent = 42.1, Used = 42.1m, Limit = 100m, Currency = "USD" }, now)!;
        var credits = WindowLine.For(new SpendLimit { Kind = SpendLimitKind.MonthlyCredits, UsedPercent = 100, Used = 5000, Limit = 5000, ResetsAtUtc = now.AddHours(51) }, now)!;

        (spend.Title, spend.Percent, spend.Note, spend.Reset, spend.AtReset, spend.Mark).Should()
            .Be(("Monthly spend", "42%", "$42.10 of $100.00", WindowLine.NoValue, WindowLine.NoValue, PaceMark.None));
        spend.Accent.Should().Be(WindowAccent.None, "its bar follows the level of use");
        spend.Tip.Should().Be("Monthly spend: 42% used, $42.10 of $100.00");
        (credits.Title, credits.Note, credits.Reset, credits.AtReset, credits.Emphasis).Should()
            .Be(("Monthly credits", "5,000 of 5,000", "2d 3h", "At limit", StateEmphasis.Critical));
        credits.Tip.Should().StartWith("Monthly credits: 100% used, at limit, 5,000 of 5,000 credits\nResets: in 2d 3h");
    }

    [TestMethod]
    public void For_SpendLimit_WithoutAmountsOrAfterItsReset_ShowsOnlyWhatIsKnown()
    {
        var now = new DateTime(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);

        WindowLine.For((SpendLimit?)null, now).Should().BeNull();
        WindowLine.For(new SpendLimit { UsedPercent = 80, ResetsAtUtc = now }, now).Should().BeNull();
        WindowLine.For(new SpendLimit(), now)!.Should().Match<WindowLine>(l => l.Percent == "0%" && l.Note == "");
    }
}
