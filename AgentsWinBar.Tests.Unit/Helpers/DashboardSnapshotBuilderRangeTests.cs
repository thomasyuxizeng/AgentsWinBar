using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using Moq;

namespace AgentsWinBar.Tests.Unit.Helpers;

/// <summary>The dashboard's cost period (today, 7, 30 or 90 days) and the comparison with the period before it.</summary>
[TestClass]
public class DashboardSnapshotBuilderRangeTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Now, TimeZoneInfo.Local));

    /// <summary>A live scan with $1 a day for the last 30 days (today included) and a model on each day.</summary>
    private static CostData Scan(string provider = "claude") => new()
    {
        Provider = provider, FetchedAt = Now, FetchOutcome = FetchOutcome.Success, TodayCostUSD = 1, TodayTokens = 100,
        Last30DaysCostUSD = 30, Last30DaysTokens = 3000,
        Daily = Enumerable.Range(0, 30).Select(i => new DailyCost
        {
            Date = Today.AddDays(-i), TotalCost = 1, TotalTokens = 100, InputTokens = 60, OutputTokens = 40,
            ModelBreakdowns = [new ModelCost { ModelName = i < 7 ? "opus" : "sonnet", TotalTokens = 100, Cost = 1 }]
        }).ToArray()
    };

    private static DashboardSnapshot Build(int rangeDays, ICostLedger? ledger = null, params UsageData[] providers) =>
        DashboardSnapshotBuilder.Build(new DashboardInputs
        {
            Providers = providers.Length > 0 ? providers : [new UsageData { Provider = "claude", FetchedAt = Now, Cost = Scan() }],
            NowUtc = Now, CostLedger = ledger,
            Settings = new AppSettings { ShowCostTotals = true, Dashboard = new DashboardViewSettings { CostRangeDays = rangeDays } }
        });

    /// <summary>A ledger whose first record is <paramref name="firstDay"/>, with $2 on every recorded day before the live 30.</summary>
    private static ICostLedger Ledger(DateOnly firstDay)
    {
        var ledger = new Mock<ICostLedger>();
        ledger.Setup(l => l.GetLifetime("claude")).Returns(new CostLedgerLifetimeResult
        {
            ByProvider = new Dictionary<string, CostLedgerProviderTotal>(StringComparer.OrdinalIgnoreCase)
            {
                ["claude"] = new() { Provider = "claude", FirstDayWithData = firstDay }
            }
        });
        ledger.Setup(l => l.GetRange("claude", It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .Returns((string? _, DateOnly from, DateOnly to) => new CostLedgerRangeResult
            {
                Days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i))
                    .Select(d => d >= firstDay
                        ? new CostLedgerDayStatus { Date = d, HasLedgerRecord = true, CostUSD = 2, TotalTokens = 200 }
                        : new CostLedgerDayStatus { Date = d }).ToArray()
            });
        ledger.Setup(l => l.GetLast30Days(It.IsAny<string?>(), It.IsAny<DateOnly?>())).Returns(new CostLedgerLast30DaysResult());
        return ledger.Object;
    }

    [TestMethod]
    public void Build_SevenDays_TotalsTheWeekAndComparesWithTheWeekBefore()
    {
        var snapshot = Build(7);
        var cost = snapshot.Providers.Single().Cost!;

        cost.RangeDays.Should().Be(7);
        cost.RangeCost.Should().Be(7);
        cost.RangeTokens.Should().Be(700);
        cost.PreviousRangeCost.Should().Be(7);
        cost.RangeCoveredFrom.Should().BeNull();
        cost.Daily.Should().HaveCount(7);
        cost.Daily[^1].Date.Should().Be(Today);
        cost.InputTokens.Should().Be(420);
        cost.TopModels.Select(m => m.ModelName).Should().Equal("opus");
        snapshot.Summary.CostRangeDays.Should().Be(7);
        snapshot.Summary.TotalCostRange.Should().Be(7);
        snapshot.Summary.TotalCostPreviousRange.Should().Be(7);
    }

    [TestMethod]
    public void Build_Today_UsesTodaysTotalsComparesWithYesterdayAndStillChartsAWeek()
    {
        var cost = Build(1).Providers.Single().Cost!;

        cost.RangeCost.Should().Be(1);
        cost.RangeTokens.Should().Be(100);
        cost.PreviousRangeCost.Should().Be(1);
        cost.Daily.Should().HaveCount(7);
    }

    [TestMethod]
    public void Build_ThirtyDays_WithoutALedger_KeepsTheScanTotalsAndMakesNoComparison()
    {
        var cost = Build(30).Providers.Single().Cost!;

        cost.RangeCost.Should().Be(30);
        cost.Last30DaysCost.Should().Be(30);
        cost.PreviousRangeCost.Should().BeNull();
        cost.TopModels.Select(m => m.ModelName).Should().Equal("sonnet", "opus");
    }

    [TestMethod]
    public void Build_ThirtyDays_WithALedgerReachingBack_ComparesWithTheThirtyDaysBefore()
    {
        var cost = Build(30, Ledger(Today.AddDays(-200))).Providers.Single().Cost!;

        cost.PreviousRangeCost.Should().Be(60);
        cost.RangeCoveredFrom.Should().BeNull();
    }

    [TestMethod]
    public void Build_NinetyDays_AddsLedgerDaysBeforeTheScanAndSaysFromWhenWhenTheLedgerStartsLater()
    {
        var first = Today.AddDays(-49);
        var cost = Build(90, Ledger(first)).Providers.Single().Cost!;

        // 30 live days at $1 plus 20 ledger days at $2
        cost.RangeCost.Should().Be(70);
        cost.RangeTokens.Should().Be(3000 + 20 * 200);
        cost.RangeCoveredFrom.Should().Be(first);
        cost.PreviousRangeCost.Should().BeNull();
        cost.Daily.Should().HaveCount(90);
        cost.Daily[0].Date.Should().Be(Today.AddDays(-89));
    }

    [TestMethod]
    public void Build_NinetyDays_WithoutALedger_CountsOnlyTheScanAndSaysSo()
    {
        var cost = Build(90).Providers.Single().Cost!;

        cost.RangeCost.Should().Be(30);
        cost.RangeCoveredFrom.Should().Be(Today.AddDays(-29));
    }

    [TestMethod]
    public void Build_Summary_HasNoPreviousTotalWhenAnyProviderLacksIt()
    {
        var withLedger = new Mock<ICostLedger>();
        withLedger.Setup(l => l.GetLast30Days(It.IsAny<string?>(), It.IsAny<DateOnly?>())).Returns(new CostLedgerLast30DaysResult());
        withLedger.Setup(l => l.GetLifetime(It.IsAny<string?>())).Returns(new CostLedgerLifetimeResult());
        var snapshot = Build(30, withLedger.Object,
            new UsageData { Provider = "claude", FetchedAt = Now, Cost = Scan() },
            new UsageData { Provider = "codex", FetchedAt = Now, Cost = Scan("codex") });

        snapshot.Summary.TotalCostRange.Should().Be(60);
        snapshot.Summary.TotalCostPreviousRange.Should().BeNull();
    }

    [TestMethod]
    public void Build_UnknownRangeInSettings_UsesThirtyDays()
    {
        Build(14).Summary.CostRangeDays.Should().Be(30);
    }
    [TestMethod]
    public void Build_SevenDays_WhenTheReadingHasNoDays_ShowsItsThirtyDaysInstead()
    {
        var cost = Build(7, null, new UsageData
        {
            Provider = "claude", FetchedAt = Now,
            Cost = new CostData { Provider = "claude", FetchedAt = Now, FetchOutcome = FetchOutcome.Success, Last30DaysCostUSD = 42, Last30DaysTokens = 900 }
        }).Providers.Single().Cost!;

        cost.RangeDays.Should().Be(30);
        cost.RangeCost.Should().Be(42);
    }

    [TestMethod]
    public void ViewSettings_IsDefaultLayout_IsNotWrittenToSettings()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(AppSettings.GetDefaults(), AppJsonSerializerContext.Default.AppSettings);

        json.Should().Contain("\"dashboard\"").And.NotContain("isDefaultLayout");
    }
}
