using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DashboardInsightsTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static DashboardWindow Window(string title, double used, double hoursToReset,
        DashboardWindowKind kind = DashboardWindowKind.Session, bool known = true) => new()
    {
        Key = title.ToLowerInvariant(), Title = title, Kind = kind, UsedPercent = used, UsedPercentKnown = known,
        ResetsAtUtc = Now.AddHours(hoursToReset)
    };

    private static DashboardProvider Provider(string id, params DashboardWindow[] windows) => new()
    {
        Id = id, DisplayName = id, Windows = windows
    };

    [TestMethod]
    public void Headroom_JudgesEachAccountByItsTightestWindowAndSortsMostRoomFirst()
    {
        var entries = DashboardInsights.Headroom(
        [
            Provider("claude", Window("Session", 10, 3), Window("Weekly", 92, 48, DashboardWindowKind.Weekly)),
            Provider("codex", Window("Session", 40, 2), Window("Weekly", 20, 100, DashboardWindowKind.Weekly))
        ], Now);

        entries.Select(e => e.ProviderId).Should().Equal("codex", "claude");
        entries[0].LeftPercent.Should().Be(60);
        entries[0].WindowTitle.Should().Be("Session");
        entries[1].LeftPercent.Should().BeApproximately(8, 1e-9);
        entries[1].WindowTitle.Should().Be("Weekly");
    }

    [TestMethod]
    public void Headroom_PerDayToLast_SpreadsWhatIsLeftOverTheDaysToReset()
    {
        var entry = DashboardInsights.Headroom([Provider("claude", Window("Weekly", 40, 72, DashboardWindowKind.Weekly))], Now).Single();

        entry.PerDayToLast.Should().BeApproximately(20, 1e-9);
    }

    [TestMethod]
    public void Headroom_PerDayToLast_IsNullForAWindowUnderADay()
    {
        DashboardInsights.Headroom([Provider("codex", Window("Session", 40, 4))], Now).Single().PerDayToLast.Should().BeNull();
    }

    [TestMethod]
    public void Headroom_SkipsSignedOutAndUnknownPercents()
    {
        var entries = DashboardInsights.Headroom(
        [
            Provider("claude", Window("Session", 10, 3)) with { AuthRequired = true },
            Provider("codex", Window("Session", 0, 3, known: false))
        ], Now);

        entries.Should().BeEmpty();
    }

    [TestMethod]
    public void Headroom_ExtraPoolsCountOnlyWhenNothingElse()
    {
        var gemini = Provider("gemini", Window("Pro", 30, 3, DashboardWindowKind.Session),
            Window("External", 99, 3, DashboardWindowKind.Extra));
        var onlyExtra = Provider("gemini:extra", Window("External", 50, 3, DashboardWindowKind.Extra));

        var entries = DashboardInsights.Headroom([gemini, onlyExtra], Now);

        entries.Single(e => e.ProviderId == "gemini").LeftPercent.Should().Be(70);
        entries.Single(e => e.ProviderId == "gemini:extra").LeftPercent.Should().Be(50);
    }

    [TestMethod]
    public void Headroom_ClampsOverLimitToZeroAndFlagsStaleAccounts()
    {
        var entry = DashboardInsights.Headroom(
            [Provider("claude", Window("Session", 104, 3)) with { UsageIsStale = true }], Now).Single();

        entry.LeftPercent.Should().Be(0);
        entry.IsStale.Should().BeTrue();
    }

    [TestMethod]
    public void SpendShares_SplitsTheRangeCostLargestFirst()
    {
        var shares = DashboardInsights.SpendShares(
        [
            Provider("claude") with { Cost = new DashboardCost { RangeCost = 30 } },
            Provider("codex") with { Cost = new DashboardCost { RangeCost = 10 } },
            Provider("gemini") with { Cost = new DashboardCost { RangeCost = 0 } },
            Provider("claude:extra")
        ]);

        shares.Select(s => (s.ProviderId, s.Percent)).Should().Equal(("claude", 75d), ("codex", 25d));
    }

    [TestMethod]
    public void SpendShares_WhenNothingSpent_IsEmpty()
    {
        DashboardInsights.SpendShares([Provider("claude") with { Cost = new DashboardCost() }]).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(1, "Today", "Today")]
    [DataRow(7, "Last 7 days", "7 days")]
    [DataRow(90, "Last 90 days", "90 days")]
    public void RangeLabels(int days, string label, string shortLabel)
    {
        DashboardInsights.RangeLabel(days).Should().Be(label);
        DashboardInsights.RangeShortLabel(days).Should().Be(shortLabel);
    }

    [TestMethod]
    public void TrendText_SaysUpDownOrAboutTheSame()
    {
        DashboardInsights.TrendText(123, 100, 7).Should().Be("Up 23% on the previous 7 days");
        DashboardInsights.TrendText(80, 100, 1).Should().Be("Down 20% on yesterday");
        DashboardInsights.TrendText(102, 100, 30).Should().Be("About the same as the previous 30 days");
        DashboardInsights.TrendText(1200, 100, 7).Should().Be("12x the previous 7 days");
    }

    [TestMethod]
    public void TrendText_WhenPreviousUnknownOrZero_IsNull()
    {
        DashboardInsights.TrendText(10, null, 7).Should().BeNull();
        DashboardInsights.TrendText(10, 0, 7).Should().BeNull();
        DashboardInsights.ChangePercent(10, 0).Should().BeNull();
    }
    [TestMethod]
    public void HeadroomLeft_RoundsDownAndSaysAtLimit()
    {
        DashboardInsights.HeadroomLeft(Entry(38.9)).Should().Be("38% left");
        DashboardInsights.HeadroomLeft(Entry(0.4)).Should().Be("At limit");
    }

    [TestMethod]
    public void HeadroomDetail_SaysWindowResetAndDailyBudget()
    {
        DashboardInsights.HeadroomDetail(Entry(42, hoursToReset: 52, perDay: 19.4), Now)
            .Should().Be("Weekly · resets in 2d 4h · about 19% a day to last");
    }

    [TestMethod]
    public void HeadroomDetail_WhenRunningOut_SaysWhenInsteadOfABudget()
    {
        var entry = Entry(20, hoursToReset: 3, perDay: null) with
        {
            Pace = new PaceProjection(PaceKind.WillRunOut, MinutesToLimit: 50, MinutesBeforeReset: 130, MinutesUntilReset: 180)
        };

        DashboardInsights.HeadroomDetail(entry, Now).Should().Be("Weekly · runs out in 50m at this pace · resets in 3h 0m");
    }

    [TestMethod]
    public void HeadroomDetail_AtLimitOrStale_SaysSo()
    {
        DashboardInsights.HeadroomDetail(Entry(0, hoursToReset: 1, perDay: null) with { IsStale = true }, Now)
            .Should().Be("Weekly · resets in 1h 0m · last known reading");
    }

    private static HeadroomEntry Entry(double left, double hoursToReset = 10, double? perDay = null) =>
        new("claude", "Claude", left, "Weekly", Now.AddHours(hoursToReset), new PaceProjection(PaceKind.OnTrack), perDay, false);
}
