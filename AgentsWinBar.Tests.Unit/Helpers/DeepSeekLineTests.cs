using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DeepSeekLineTests
{
    // A Tuesday
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly DeepSeekCounts Counts = new(1_016, 1_000_000, 86_000_000, 0, 500_000, 0);

    [TestMethod]
    public void For_WhenNothingIsOnRecord_ReturnsNoRows()
    {
        DeepSeekLine.For(null, Now, TimeZoneInfo.Utc).Should().BeEmpty();
        // An OpenCode user who never used the model: a readable source with nothing in it
        Lines(Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, counts: new(0, 0, 0, 0, 0, 0))),
            Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek)) with { UsageState = DeepSeekSourceState.Unavailable }).Should().BeEmpty();
    }

    [TestMethod]
    public void For_WhenRouteHasTwoWindows_NamesOnlyTheFirstRow()
    {
        var lines = Lines(Meter(DeepSeekRoute.Vercel,
            Window(DeepSeekWindowKind.FiveHours, -1, 4, true, Counts, new(DeepSeekUnit.Usd, 1.957m, 10)),
            Window(DeepSeekWindowKind.BillingMonth, -24, 24 * 30, true, Counts, new(DeepSeekUnit.Usd, 1.957m, 50))));

        lines.Select(l => (l.IsFirst, l.Name, l.Plan, l.Window)).Should().Equal(
            (true, "Vercel", "Token Pass", "5-hour"), (false, "Vercel", "Token Pass", "Monthly"));
        lines[0].BlockedUntil.Should().Be("—");
        lines[1].BlockedUntil.Should().BeEmpty();
        (lines[0].Used, lines[0].Allowance, lines[0].Reset).Should().Be(("~20%", "~$1.96 of $10", "~4h 0m"));
        (lines[0].UsedPercent, lines[0].TimePercent).Should().Be((19.6, 20));
        (lines[0].Requests, lines[0].Tokens).Should().Be(("1,016", "87.5M"));
    }

    [TestMethod]
    public void For_WhenBlocked_ShowsAtLimitWhateverTheEstimate()
    {
        var until = Now.AddDays(6);
        var line = Lines(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24, 24 * 6, false, Counts,
            new(DeepSeekUnit.CountedTokens, 637_300, 641_000))) with { LastLimit = new(Now.AddHours(-1), until, false), BlockedUntilUtc = until }).Single();

        (line.Used, line.UsedPercent, line.IsBlocked).Should().Be(("At limit", 100, true));
        line.Allowance.Should().Be("~637K of ~641K");
        line.BlockedUntil.Should().Be(WindowLine.When(until.UtcDateTime, TimeZoneInfo.Utc));
        line.Reset.Should().Be("6d 0h");
        line.Tip.Should().Contain("Estimated use: ~99%");
    }

    [TestMethod]
    public void For_WhenRouteWithTwoWindowsIsBlocked_KeepsBothEstimates()
    {
        var until = Now.AddHours(3);
        var lines = Lines(Meter(DeepSeekRoute.Vercel,
            Window(DeepSeekWindowKind.FiveHours, -1, 4, true, Counts, new(DeepSeekUnit.Usd, 9.9m, 10)),
            Window(DeepSeekWindowKind.BillingMonth, -24, 24 * 30, true, Counts, new(DeepSeekUnit.Usd, 9.9m, 50)))
            with { LastLimit = new(Now, until, false), BlockedUntilUtc = until });

        lines.Select(l => l.Used).Should().Equal("~99%", "~20%");
        lines[0].IsBlocked.Should().BeTrue();
        lines[1].BlockedUntil.Should().BeEmpty();
    }

    [TestMethod]
    public void For_WhenBlockEndedSinceTheReading_NoLongerShowsIt()
    {
        var until = Now.AddMinutes(-1);
        var line = Lines(Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, counts: Counts))
            with { LastLimit = new(Now.AddHours(-2), until, true), BlockedUntilUtc = until }).Single();

        (line.Used, line.UsedPercent, line.IsBlocked, line.BlockedUntil).Should().Be(("—", -1, false, "—"));
        line.Tip.Should().Contain("Last limit hit").And.NotContain("Blocked until");
    }

    [TestMethod]
    public void For_WhenRetryTimeIsAGuess_MarksIt()
    {
        var until = Now.AddMinutes(75);
        var line = Lines(Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, 1.25, true, Counts))
            with { LastLimit = new(Now, until, true), BlockedUntilUtc = until }).Single();

        line.BlockedUntil.Should().StartWith("~");
        line.Reset.Should().Be("~1h 15m");
    }

    [TestMethod]
    public void For_WhenWindowEndedSinceTheReading_DropsItsNumbers()
    {
        var line = Lines(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24 * 7, 0, false, Counts,
            new(DeepSeekUnit.CountedTokens, 300_000, 641_000)))).Single();

        (line.Used, line.Allowance, line.Requests, line.Tokens, line.Reset).Should().Be(("—", "—", "—", "—", "—"));
        (line.UsedPercent, line.TimePercent).Should().Be((-1, -1));
        line.Tip.Should().Contain("Reset since the last reading");
    }

    [TestMethod]
    public void For_WhenAllowanceIsUnknown_ShowsCountsWithoutABar()
    {
        var line = Lines(Meter(DeepSeekRoute.TokenHarbor, Window(DeepSeekWindowKind.SevenDays, -24 * 7, null, true, Counts))).Single();

        (line.Window, line.Used, line.Allowance, line.UsedPercent).Should().Be(("Last 7d", "—", "—", -1));
        line.Requests.Should().Be("1,016");
    }

    [TestMethod]
    public void For_WhenBlockedWithoutAnAllowance_SaysSoWithoutABar()
    {
        var until = Now.AddDays(1);
        var line = Lines(Meter(DeepSeekRoute.TokenHarbor, Window(DeepSeekWindowKind.SevenDays, -24 * 6, 24, false, Counts))
            with { LastLimit = new(Now, until, false), BlockedUntilUtc = until }).Single();

        (line.Window, line.Used, line.IsAtLimit, line.UsedPercent).Should().Be(("7-day", "At limit", true, -1));
        var row = line.ToWindowLine();
        (row.Title, row.Percent, row.AtReset, line.CountsText).Should().Be(("Token Harbor", "—", "At limit", "7-day · 1,016 requests · 87.5M tokens"));
    }

    [TestMethod]
    public void ToWindowLine_WhenRouteWithTwoWindowsIsBlocked_SaysSoOnce()
    {
        var until = Now.AddHours(3);
        var rows = Lines(Meter(DeepSeekRoute.Vercel,
            Window(DeepSeekWindowKind.FiveHours, -1, 4, true, Counts, new(DeepSeekUnit.Usd, 9.98m, 10)),
            Window(DeepSeekWindowKind.BillingMonth, -24, 24 * 30, true, Counts, new(DeepSeekUnit.Usd, 9.98m, 50)))
            with { LastLimit = new(Now, until, false), BlockedUntilUtc = until }).Select(l => l.ToWindowLine()).ToList();

        rows.Select(r => (r.Title, r.Percent, r.AtReset)).Should().Equal(
            ("Vercel · 5-hour", ">99%", "Blocked"), ("Vercel · Monthly", "~20%", ""));
    }

    [TestMethod]
    public void For_WhenRecordsCannotBeRead_ShowsNoZeros()
    {
        var lines = Lines(
            Meter(DeepSeekRoute.TokenHarbor, Window(DeepSeekWindowKind.SevenDays, -24, counts: null))
                with { UsageState = DeepSeekSourceState.Unavailable, LimitSourceAvailable = false },
            Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, counts: Counts)));

        (lines[0].Requests, lines[0].Tokens, lines[0].BlockedUntil).Should().Be(("—", "—", "Unknown"));
        lines[0].Tip.Should().Contain("no records on this PC could be read");
        lines[0].CountsText.Should().Be("Last 7d");
    }

    [TestMethod]
    public void For_WhenRecordsAreIncomplete_ShowsAtLeast()
    {
        var line = Lines(Meter(DeepSeekRoute.Dlnew, Window(DeepSeekWindowKind.UtcWeek, -24, 24 * 6, false, Counts,
            new(DeepSeekUnit.CountedTokens, 300_000, 641_000))) with { UsageState = DeepSeekSourceState.Partial }).Single();

        (line.Used, line.Allowance, line.Requests, line.Tokens).Should().Be(("~47%+", "~300K+ of ~641K", "1,016+", "87.5M+"));
        line.Tip.Should().Contain("at least this much");
    }

    [TestMethod]
    [DataRow(0.0, "~0%")]
    [DataRow(0.01, "<1%")]
    [DataRow(10.42, "~104%")]
    public void For_WhenEstimateIsAtAnEdge_ShowsIt(double used, string expected) =>
        Lines(Meter(DeepSeekRoute.Vercel, Window(DeepSeekWindowKind.FiveHours, -1, 4, true, Counts, new(DeepSeekUnit.Usd, (decimal)used, 10))))
            .Single().Used.Should().Be(expected);

    [TestMethod]
    public void For_WhenFiveHoursHaveNotStarted_HasNoReset()
    {
        var line = Lines(Meter(DeepSeekRoute.Vercel, new DeepSeekWindow(DeepSeekWindowKind.FiveHours, null, null, true, new(0, 0, 0, 0, 0, 0),
            new(DeepSeekUnit.Usd, 0, 10))), Meter(DeepSeekRoute.OpenCode, Window(DeepSeekWindowKind.RecentTwoHours, -2, counts: Counts)))[0];

        (line.Used, line.Reset, line.TimePercent).Should().Be(("~0%", "—", -1));
        line.Tip.Should().Contain("not started");
    }

    private static IReadOnlyList<DeepSeekLine> Lines(params DeepSeekMeter[] routes) => DeepSeekLine.For(new(Now.AddMinutes(-2), routes), Now, TimeZoneInfo.Utc);

    private static DeepSeekMeter Meter(DeepSeekRoute route, params DeepSeekWindow[] windows) => new(route, DeepSeekSourceState.Available, true, null, null, windows);

    private static DeepSeekWindow Window(DeepSeekWindowKind kind, double startHours = -2, double? resetHours = null, bool estimated = true,
        DeepSeekCounts? counts = null, DeepSeekEstimate? estimate = null) =>
        new(kind, Now.AddHours(startHours), resetHours is { } h ? Now.AddHours(h) : null, estimated, counts, estimate);
}
