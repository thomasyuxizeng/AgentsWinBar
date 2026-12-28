using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DeepSeekMiniTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void Readings_WhenVercelIsShown_HasItsTwoWindowsInOrder()
    {
        var reading = DeepSeekMini.Readings(Usage(), [DeepSeekRoute.Vercel], Now).Single();

        (reading.Provider, reading.AccountLabel, reading.AccountMark).Should().Be(("deepseek", "Vercel", string.Empty));
        var bars = WidgetBarSelector.Pick(reading, Now.UtcDateTime);
        bars.Select(b => (b.Title, b.Window.PercentText, b.Accent)).Should().Equal(
            ("5-hour (estimated)", "20%", WindowAccent.None), ("Monthly (estimated)", "4%", WindowAccent.None));
        bars[0].Window.WindowMinutes.Should().Be(300);
        DeepSeekMini.HasOneBar(reading).Should().BeFalse();
    }

    [TestMethod]
    public void Readings_WhenTwoRoutesAreShown_MarksWhichIsWhich()
    {
        var readings = DeepSeekMini.Readings(Usage(), [DeepSeekRoute.Dlnew, DeepSeekRoute.Vercel], Now);
        readings.Select(r => r.AccountMark).Should().Equal("D", "V");
        DeepSeekMini.HasOneBar(readings[0]).Should().BeTrue();
    }

    [TestMethod]
    public void Readings_WhenTheOnlyWindowIsBlocked_IsFull()
    {
        var reading = DeepSeekMini.Readings(Usage(blockedUntil: Now.AddDays(6)), [DeepSeekRoute.Dlnew], Now).Single();
        reading.ExtraWindows.Single().Window.Percent.Should().Be(100);
    }

    [TestMethod]
    public void Readings_WhenWindowEndedSinceTheReading_DropsItsBar()
    {
        var reading = DeepSeekMini.Readings(Usage(), [DeepSeekRoute.Vercel], Now.AddHours(5)).Single();
        reading.ExtraWindows.Select(w => w.Title).Should().Equal("Monthly (estimated)");
    }

    [TestMethod]
    public void Readings_BeforeTheFirstReading_AreLoading()
    {
        var reading = DeepSeekMini.Readings(null, [DeepSeekRoute.Vercel], Now).Single();
        (reading.IsLoading, reading.ExtraWindows.Count, DeepSeekMini.HasOneBar(reading)).Should().Be((true, 0, false));
        DeepSeekMini.Readings(null, [], Now).Should().BeEmpty();
    }

    private static DeepSeekUsage Usage(DateTimeOffset? blockedUntil = null) => new(Now,
    [
        new(DeepSeekRoute.Dlnew, DeepSeekSourceState.Available, true, blockedUntil is { } until ? new(Now, until, false) : null, blockedUntil,
            [new(DeepSeekWindowKind.UtcWeek, Now.AddDays(-1), Now.AddDays(6), false, null, new(DeepSeekUnit.CountedTokens, 300_000, 641_000))]),
        new(DeepSeekRoute.Vercel, DeepSeekSourceState.Available, true, null, null,
        [
            new(DeepSeekWindowKind.FiveHours, Now.AddHours(-1), Now.AddHours(4), true, null, new(DeepSeekUnit.Usd, 1.957m, 10)),
            new(DeepSeekWindowKind.BillingMonth, Now.AddDays(-1), Now.AddDays(30), true, null, new(DeepSeekUnit.Usd, 1.957m, 50))
        ])
    ]);
}
