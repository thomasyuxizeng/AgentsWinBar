using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WeekOutlookCalculatorTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WeekReset = Now.AddDays(3);

    private static UsageWindow Session => new() { ReportedPercent = 20, WindowMinutes = 300, ResetAt = Now.AddHours(2) };
    private static UsageWindow Weekly(double used) => new() { ReportedPercent = used, WindowMinutes = 10080, ResetAt = WeekReset };

    private static UsageHistorySample Sample(string key, DateTime at, double used, DateTime? reset) =>
        new() { Provider = "claude", WindowKey = key, Timestamp = at, UsedPercent = used, ResetsAt = reset };

    /// <summary>Two sessions, each climbing to 100% over five hours, while the week gains <paramref name="weekPerSession"/> points each.</summary>
    private static List<UsageHistorySample> TwoFullSessions(double weekPerSession)
    {
        var samples = new List<UsageHistorySample>();
        for (var s = 0; s < 2; s++)
        {
            var start = Now.AddHours(-11 + s * 5);
            for (var step = 0; step <= 28; step++)
            {
                var at = start.AddMinutes(step * 10);
                samples.Add(Sample("session", at, step * 100 / 28.0, start.AddHours(5)));
                samples.Add(Sample("weekly", at, (s + step / 28.0) * weekPerSession, WeekReset));
            }
        }
        return samples;
    }

    [TestMethod]
    public void Build_LearnsWhatAFullSessionCostsTheWeek()
    {
        var outlook = WeekOutlookCalculator.Build(TwoFullSessions(10), Session, Weekly(74), Now)!;

        // 26% left at 10 points a session, told in halves rounded down
        outlook.FullSessionsLeft.Should().Be(2.5);
        outlook.SessionsFitReset.Should().BeFalse();
        outlook.LastWeekUsedPercent.Should().BeNull();
        WeekOutlookCalculator.Text(outlook).Should().Be("About 2.5 full sessions left this week");
    }

    [TestMethod]
    public void Build_WhenTheWeekOutlastsEverySessionThatFits_SaysSo()
    {
        // 90% left at 2 points a session is 45 sessions; only 14 fit in three days
        var outlook = WeekOutlookCalculator.Build(TwoFullSessions(2), Session, Weekly(10), Now)!;

        outlook.SessionsFitReset.Should().BeTrue();
        WeekOutlookCalculator.Text(outlook).Should().Be("Enough for nonstop sessions this week");
    }

    [TestMethod]
    public void Build_WithTooLittleUse_GivesNoSessionCount() =>
        WeekOutlookCalculator.Build(TwoFullSessions(10).Take(30).ToList(), Session, Weekly(50), Now).Should().BeNull();

    [TestMethod]
    public void Build_IgnoresWhatHappenedWhileTheAppWasNotWatching()
    {
        var samples = TwoFullSessions(10);
        // The app was closed for a day: the week had moved by 40 points when it came back
        samples.InsertRange(0,
        [
            Sample("weekly", Now.AddDays(-2), 0, WeekReset), Sample("session", Now.AddDays(-2), 0, Now.AddDays(-2).AddHours(5)),
            Sample("weekly", Now.AddDays(-1), 40, WeekReset), Sample("session", Now.AddDays(-1), 5, Now.AddDays(-1).AddHours(5))
        ]);

        WeekOutlookCalculator.Build(samples, Session, Weekly(74), Now)!.FullSessionsLeft.Should().Be(2.5);
    }

    [TestMethod]
    public void Build_SamplesOutOfOrder_GiveTheSameAnswer()
    {
        var samples = TwoFullSessions(10);
        samples.Reverse();

        WeekOutlookCalculator.Build(samples, Session, Weekly(74), Now)!.FullSessionsLeft.Should().Be(2.5);
    }

    [TestMethod]
    public void Build_ReadsHowLastWeekEnded()
    {
        var lastReset = WeekReset.AddDays(-7);
        var samples = new[]
        {
            Sample("weekly", lastReset.AddHours(-30), 50, lastReset), Sample("weekly", lastReset.AddHours(-2), 63.6, lastReset),
            Sample("weekly", lastReset.AddHours(3), 1, WeekReset)
        };

        var outlook = WeekOutlookCalculator.Build(samples, Session, Weekly(20), Now)!;

        outlook.LastWeekUsedPercent.Should().Be(64);
        outlook.FullSessionsLeft.Should().BeNull();
        WeekOutlookCalculator.Text(outlook).Should().Be("Last week 64% used");
    }

    [TestMethod]
    public void Build_WhenLastWeeksEndWasNotSeen_DoesNotGuessIt()
    {
        var lastReset = WeekReset.AddDays(-7);

        WeekOutlookCalculator.Build([Sample("weekly", lastReset.AddHours(-20), 50, lastReset)], Session, Weekly(20), Now).Should().BeNull();
    }

    [TestMethod]
    public void Build_WithoutSamplesOrAWeeklyWindow_IsNull()
    {
        WeekOutlookCalculator.Build([], Session, Weekly(20), Now).Should().BeNull();
        WeekOutlookCalculator.Build(TwoFullSessions(10), Session, null, Now).Should().BeNull();
    }

    [TestMethod]
    [DataRow(0.0, "Less than half a full session left this week · last week 94% used")]
    [DataRow(0.5, "About half a full session left this week · last week 94% used")]
    [DataRow(1.0, "About 1 full session left this week · last week 94% used")]
    [DataRow(12.0, "About 12 full sessions left this week · last week 94% used")]
    public void Text_WordsTheCount(double sessions, string expected) =>
        WeekOutlookCalculator.Text(new WeekOutlook(sessions, false, 94)).Should().Be(expected);

    [TestMethod]
    public void Text_WithNothingToSay_IsEmpty() => WeekOutlookCalculator.Text(null).Should().BeEmpty();

    [TestMethod]
    [DataRow(0.0, 50, "0")]
    [DataRow(0.4, 50, "0")]
    [DataRow(0.5, 50, "0.5")]
    [DataRow(2.5, 50, "2.5")]
    [DataRow(9.0, 50, "9")]
    [DataRow(12.0, 50, "10+")]
    [DataRow(12.0, 100, "0")]
    public void SessionsLeft_IsTheCountAlone(double sessions, double weeklyUsed, string expected) =>
        WeekOutlookCalculator.SessionsLeft(new WeekOutlook(sessions, false, 94), weeklyUsed).Should().Be(expected);

    [TestMethod]
    public void SessionsLeft_WhenUnknown_IsEmpty()
    {
        WeekOutlookCalculator.SessionsLeft(null, 50).Should().BeEmpty();
        WeekOutlookCalculator.SessionsLeft(new WeekOutlook(null, false, 94), 50).Should().BeEmpty();
    }
}
