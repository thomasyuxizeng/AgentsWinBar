using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DailyPeakBuilderTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);

    private static UsageHistorySample At(int daysAgo, int hourUtc, double used) => new()
    {
        Provider = "claude", WindowKey = "session", UsedPercent = used,
        Timestamp = Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hourUtc, 0), DateTimeKind.Utc)
    };

    [TestMethod]
    public void Build_KeepsEachDaysHighestAndLeavesUnseenDaysOpen()
    {
        var peaks = DailyPeakBuilder.Build([At(0, 9, 20), At(0, 14, 71), At(0, 18, 5), At(2, 10, 96), At(30, 10, 99)], Today, 7, TimeZoneInfo.Utc);

        peaks.Should().HaveCount(7);
        peaks[^1].Should().Be(new DailyPeak(Today, 71));
        peaks[^2].Percent.Should().BeNull();
        peaks[^3].Percent.Should().Be(96);
        peaks[0].Date.Should().Be(Today.AddDays(-6));
    }

    [TestMethod]
    public void Build_CountsDaysInTheGivenZone()
    {
        var korea = TimeZoneInfo.CreateCustomTimeZone("KST", TimeSpan.FromHours(9), "KST", "KST");

        // 20:00 UTC yesterday is already today in Korea
        DailyPeakBuilder.Build([At(1, 20, 40)], Today, 7, korea)[^1].Percent.Should().Be(40);
    }

    [TestMethod]
    [DataRow(1, 7)]
    [DataRow(7, 7)]
    [DataRow(30, 14)]
    [DataRow(90, 14)]
    public void Days_StaysBetweenAWeekAndWhatIsKept(int range, int expected) => DailyPeakBuilder.Days(range).Should().Be(expected);

    [TestMethod]
    public void Summary_CountsTheDaysNearTheLimitAmongThoseSeen()
    {
        DailyPeakBuilder.Summary([new(Today, 91), new(Today, null), new(Today, 40), new(Today, 100)]).Should().Be("Reached 90% on 2 of 3 days");
        DailyPeakBuilder.Summary([new(Today, 62.9), new(Today, 40)]).Should().Be("Highest 62% in 2 days");
        DailyPeakBuilder.Summary([new(Today, null)]).Should().Be("No readings in these days yet");
    }

    [TestMethod]
    public void Short_IsTheSummaryAsNumbers()
    {
        DailyPeakBuilder.Short([new(Today, 91), new(Today, null), new(Today, 40), new(Today, 100)]).Should().Be("≥90% on 2/3 days");
        DailyPeakBuilder.Short([new(Today, 62.9), new(Today, 40)]).Should().Be("Max 62%");
        DailyPeakBuilder.Short([new(Today, null)]).Should().Be("No readings");
    }
}
