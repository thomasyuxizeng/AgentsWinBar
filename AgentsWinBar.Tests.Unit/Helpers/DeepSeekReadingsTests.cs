using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DeepSeekReadingsTests
{
    // A Tuesday
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly DeepSeekCounts Counts = new(1_016, 1_000_000, 86_000_000, 0, 500_000, 0);

    [TestMethod]
    public void For_WhenNothingIsOnRecord_ReturnsNothing()
    {
        var unused = Meter(DeepSeekRoute.Vercel, Window(DeepSeekWindowKind.BillingMonth, -24, 700, new(0, 0, 0, 0, 0, 0), Usd(0, 50)));
        DeepSeekReadings.For(new(Now, [unused]), [DeepSeekRoute.Vercel], Now).Should().BeEmpty();
    }

    [TestMethod]
    public void For_WhenAnotherRouteHasRecords_ShowsAnUnusedOneAtZero()
    {
        var unused = Meter(DeepSeekRoute.Vercel, new DeepSeekWindow(DeepSeekWindowKind.FiveHours, null, null, true, new(0, 0, 0, 0, 0, 0), Usd(0, 10)));
        var used = Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, null, Counts));
        var session = DeepSeekReadings.For(new(Now, [used, unused]), [DeepSeekRoute.Vercel], Now).Single().Session!;
        (session.Percent, session.ResetAt, session.WindowMinutes).Should().Be((0, null, 300));
    }

    [TestMethod]
    public void For_WhenVercel_IsAnAccountWithTwoWindows()
    {
        var card = Card(Vercel());

        (card.Id, card.DisplayName, card.Plan, card.IsEstimate).Should().Be(("deepseek:vercel", "DeepSeek · Vercel", "Token Pass", true));
        var lines = card.Windows.Select(w => WindowLine.For(w, Now.UtcDateTime)).ToList();
        lines.Select(l => (l.Title, l.Percent, l.HasMeter, l.Accent)).Should().Equal(
            ("5-hour", "20%", true, WindowAccent.None), ("Monthly", "4%", true, WindowAccent.None));
        lines[0].Tip.Should().Contain("Estimated: $1.96 of $10 at list prices").And.Contain("Counted on this PC: 1,016 requests, 87.5M tokens")
            .And.Contain("Reset time: estimated");
    }

    [TestMethod]
    public void For_WhenVercel_IsRankedByItsMonth()
    {
        var allowance = AllowanceRanking.Rank([Card(Vercel())], Now.UtcDateTime).Single();
        (allowance.Name, allowance.Line.Percent, allowance.Session!.Percent).Should().Be(("DeepSeek · Vercel monthly", "4%", "20%"));
    }

    [TestMethod]
    [DataRow(3, 100, 4)]
    [DataRow(48, 20, 100)]
    public void For_WhenVercelIsBlocked_PutsItOnTheWindowThatCanLastThatLong(int hours, double session, double month)
    {
        var until = Now.AddHours(hours);
        var reading = Reading(Vercel() with { LastLimit = new(Now, until, false), BlockedUntilUtc = until });
        Math.Round(reading.Session!.Percent).Should().Be(session);
        Math.Round(reading.ExtraWindows.Single().Window.Percent).Should().Be(month);
        (session == 100 ? reading.Session : reading.ExtraWindows.Single().Window).ResetAt.Should().Be(until.UtcDateTime);
    }

    [TestMethod]
    public void For_WhenDlnewIsBlocked_IsAtLimitWhateverTheEstimate()
    {
        var until = Now.AddDays(6);
        var reading = Reading(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24, 144, Counts, new(DeepSeekUnit.CountedTokens, 637_300, 641_000)))
            with { LastLimit = new(Now, until, false), BlockedUntilUtc = until });
        var line = WindowLine.For("Weekly", reading.Weekly!, Now.UtcDateTime);
        (line.Percent, line.AtReset, line.HasMeter, reading.IsEstimate).Should().Be(("100%", "At limit", true, false));
    }

    [TestMethod]
    public void For_WhenOnlyTheEstimateIsAtTheAllowance_IsStillAnEstimate()
    {
        var reading = Reading(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24, 144, Counts, new(DeepSeekUnit.CountedTokens, 700_000, 641_000))));
        (reading.Weekly!.Percent, reading.Weekly.ResetAt, reading.IsEstimate).Should().Be((100, Now.AddHours(144).UtcDateTime, true));
    }

    [TestMethod]
    public void For_WhenAllowanceIsNotKnown_HasNoBarButItsCounts()
    {
        var until = Now.AddHours(26);
        var card = Card(Meter(DeepSeekRoute.TokenHarbor, Window(DeepSeekWindowKind.SevenDays, -142, 26, Counts))
            with { LastLimit = new(Now, until, false), BlockedUntilUtc = until });
        var window = card.Windows.Single();
        var line = WindowLine.For(window, Now.UtcDateTime);

        (line.Title, line.Percent, line.HasMeter, line.AtReset, line.Reset).Should().Be(("Weekly", "—", false, "At limit", "1d 2h"));
        line.Tip.Should().StartWith("Weekly: at limit\n");
        (window.Counted!.RequestsText, window.Counted.TokensText, card.IsEstimate).Should().Be(("1,016", "87.5M", false));
        AllowanceRanking.Rank([card], Now.UtcDateTime).Should().BeEmpty();
        DashboardGlance.Attention([card], Now.UtcDateTime).Single().Name.Should().Be("DeepSeek · Token Harbor weekly");
    }

    [TestMethod]
    public void For_WhenAllowanceIsNotKnownAndNotBlocked_SaysOnlyWhatWasCounted()
    {
        var reading = Reading(Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, null, Counts)));
        reading.SessionLabel.Should().Be("2-hour");
        var line = WindowLine.For(reading.SessionLabel, reading.Session!, Now.UtcDateTime);
        (line.Percent, line.AtReset, line.Reset, line.Note).Should().Be(("—", "—", "—", "1,016 requests"));
        CardNarration.Card("DeepSeek · OpenCode", reading, Now.UtcDateTime).Should().Be("DeepSeek · OpenCode. 2-hour limit not known, 1,016 requests, 87.5M tokens");
    }

    [TestMethod]
    public void For_WhenBlockAndWindowEndedSinceTheReading_StartsEmpty()
    {
        var reading = Reading(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -168, 0, Counts, new(DeepSeekUnit.CountedTokens, 637_300, 641_000)))
            with { LastLimit = new(Now.AddDays(-1), Now, false), BlockedUntilUtc = Now });
        (reading.Weekly!.Percent, reading.Weekly.ResetAt, reading.Weekly.Counted).Should().Be((0, null, null));
    }

    [TestMethod]
    public void For_WhenRecordsAreIncomplete_SaysAtLeast()
    {
        var reading = Reading(Vercel() with { UsageState = DeepSeekSourceState.Partial });
        reading.Session!.Detail.Should().Contain("Estimated: at least $1.96").And.Contain("1,016+ requests, 87.5M+ tokens");
    }

    [TestMethod]
    public void For_WhenRecordsCannotBeRead_HasNoWindows()
    {
        var reading = Reading(Meter(DeepSeekRoute.Vercel, Window(DeepSeekWindowKind.FiveHours, -1, 4)) with
            { UsageState = DeepSeekSourceState.Unavailable, LastLimit = new(Now.AddDays(-2), null, true) });
        reading.HasUsage.Should().BeFalse();
        // Nothing to sign in to or to retry
        var card = DashboardSnapshotBuilder.Build(new DashboardInputs { Providers = [reading], NowUtc = Now.UtcDateTime }).Providers.Single();
        (DashboardGlance.IsSignedOut(card), card.Error, card.AuthHint).Should().Be((false, null, null));
        DashboardGlance.Attention([card], Now.UtcDateTime).Should().BeEmpty();
    }

    [TestMethod]
    public void For_WhenTwoRoutesShareADisplay_MarksThem()
    {
        var usage = new DeepSeekUsage(Now, [Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24, 144, Counts, new(DeepSeekUnit.CountedTokens, 1, 10))), Vercel()]);
        var readings = DeepSeekReadings.For(usage, [DeepSeekRoute.Dlnew, DeepSeekRoute.Vercel], Now);
        readings.Select(r => (r.AccountMark, DeepSeekReadings.HasOneBar(r, WidgetBarSelector.Pick(r, Now.UtcDateTime).ElementAtOrDefault(1))))
            .Should().Equal(("D", true), ("V", false));
        DeepSeekReadings.For(null, [DeepSeekRoute.Vercel], Now).Single().Should().Match<UsageData>(r => r.IsLoading && r.AccountMark == "");
    }

    private static UsageData Reading(DeepSeekMeter meter) => DeepSeekReadings.For(new(Now, [meter]), [meter.Route], Now).Single();

    private static DashboardProvider Card(DeepSeekMeter meter) =>
        DashboardSnapshotBuilder.Build(new DashboardInputs { Providers = [Reading(meter)], NowUtc = Now.UtcDateTime }).Providers.Single();

    private static DeepSeekMeter Vercel() => Meter(DeepSeekRoute.Vercel, Window(DeepSeekWindowKind.FiveHours, -1, 4, Counts, Usd(1.957m, 10)),
        Window(DeepSeekWindowKind.BillingMonth, -24, 24 * 30, Counts, Usd(1.957m, 50)));

    private static DeepSeekEstimate Usd(decimal used, decimal of) => new(DeepSeekUnit.Usd, used, of);

    private static DeepSeekMeter Meter(DeepSeekRoute route, params DeepSeekWindow[] windows) => new(route, DeepSeekSourceState.Available, true, null, null, windows);

    private static DeepSeekWindow Window(DeepSeekWindowKind kind, double startHours, double? resetHours, DeepSeekCounts? counts = null, DeepSeekEstimate? estimate = null) =>
        new(kind, Now.AddHours(startHours), resetHours is { } h ? Now.AddHours(h) : null, true, counts, estimate);
}
