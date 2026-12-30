using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentsWinBar.Tests.Unit.Services;

[TestClass]
public class DashboardServiceDeepSeekTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
    private readonly AppSettings _values = new();
    private readonly Mock<IDeepSeekUsageService> _reader = new();
    private readonly DashboardService _dashboard;
    private readonly UsageHistoryStore _history = new();
    private readonly Clock _clock = new();
    private readonly Mock<ICostLedger> _ledger = new();

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public DashboardServiceDeepSeekTests()
    {
        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Settings).Returns(_values);
        settings.SetupGet(s => s.SettingsFilePath).Returns(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "settings.json"));
        _dashboard = new(settings.Object, _history, new(_history, settings.Object, NullLogger<UsageHistoryPersistence>.Instance), new ActivityLog(),
            new Mock<ICodexBarService>().Object, NullLogger<DashboardService>.Instance, _clock, _ledger.Object, deepSeek: _reader.Object);
        _ledger.Setup(l => l.GetLast30Days(It.IsAny<string?>(), It.IsAny<DateOnly?>())).Returns(new CostLedgerLast30DaysResult());
    }

    [TestMethod]
    public async Task GetSnapshot_AfterARead_HasOnlyTheDashboardsRoutes()
    {
        Reads(Now);
        _dashboard.GetSnapshot([], null).Providers.Should().BeEmpty();

        await _dashboard.RefreshDeepSeekAsync();

        _dashboard.DeepSeek!.Routes.Should().HaveCount(4);
        Shown().Should().Equal("DeepSeek · Vercel");
        _values.DeepSeek.Set(DeepSeekPlace.Dashboard, DeepSeekRoute.OpenCode, true);
        Shown().Should().Equal("DeepSeek · OpenCode", "DeepSeek · Vercel");

        IEnumerable<string> Shown() => _dashboard.GetSnapshot([], null).Providers.Select(p => p.DisplayName);
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WithACost_ShowsItAndRecordsItInTheLedger()
    {
        var today = DateOnly.FromDateTime(Now.ToLocalTime().DateTime);
        var spend = new DeepSeekSpend([new() { Date = today, TotalCost = 2, TotalTokens = 20 }], today, 4, Now);
        DeepSeekUsage Usage(DeepSeekSpend cost) => new(Now, [new(DeepSeekRoute.Vercel, DeepSeekSourceState.Available, true, new(Now, null, false), null, [], Spend: cost)]);
        _reader.SetupSequence(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Usage(spend)).ReturnsAsync(Usage(spend with { IsStale = true }));
        _values.ShowCostTotals = true;
        var recorded = new List<CostData>();
        _ledger.Setup(l => l.RecordScansAsync(It.IsAny<IReadOnlyList<CostData>>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<CostData> scans, DateTime? _, CancellationToken _) => recorded.AddRange(scans)).Returns(Task.CompletedTask);

        await _dashboard.RefreshDeepSeekAsync();

        var summary = _dashboard.GetSnapshot([], null).Summary;
        (summary.TotalCostRange, summary.TotalTokensRange).Should().Be((2m, 20L));
        await _dashboard.RefreshDeepSeekAsync();
        recorded.Should().ContainSingle("an old reading is not recorded").Which.Provider.Should().Be("deepseek:vercel");
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenTheSourceChanges_ChartsOnlyTheOneShown()
    {
        var reset = Now.AddHours(3);
        DeepSeekUsage Usage(DateTimeOffset at, DeepSeekWindow window, DateTimeOffset? api = null) => new(at,
            [new(DeepSeekRoute.Vercel, DeepSeekSourceState.Available, true, null, null, [window], ApiReadUtc: api)]);
        var counts = new DeepSeekCounts(2, 1, 0, 0, 0, 0);
        var estimated = new DeepSeekWindow(DeepSeekWindowKind.FiveHours, Now.AddHours(-2), reset, true, counts, new(DeepSeekUnit.Usd, 2, 10),
            Course: _ => [new(Now.AddHours(-2), 5, reset), new(Now.AddHours(-1), 12, reset)]);
        var live = new DeepSeekWindow(DeepSeekWindowKind.FiveHours, Now.AddHours(-2), reset, false, counts, null, new(35));
        _reader.SetupSequence(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Usage(Now, estimated)).ReturnsAsync(Usage(Now, live, Now));

        await _dashboard.RefreshDeepSeekAsync();
        Charted().Should().Equal(5, 12, 20);
        await _dashboard.RefreshDeepSeekAsync();
        Charted().Should().Equal(35);

        IEnumerable<double> Charted() => _dashboard.GetSnapshot([], null).Providers.Single().Windows.Single().History.Usage.Select(p => p.UsedPercent);
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenReadAgain_AsksForTheCourseSinceTheLastSample()
    {
        var asked = new List<DateTimeOffset?>();
        var window = new DeepSeekWindow(DeepSeekWindowKind.UtcWeek, Now.AddDays(-1), Now.AddDays(6), false, new(1, 1, 0, 0, 0, 0),
            new(DeepSeekUnit.CountedTokens, 2, 10), Course: after => { asked.Add(after); return [new(Now.AddHours(-1), 20, Now.AddDays(6))]; });
        _reader.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new DeepSeekUsage(Now,
            [new(DeepSeekRoute.Dlnew, DeepSeekSourceState.Available, true, null, null, [window])]));

        await _dashboard.RefreshDeepSeekAsync();
        await _dashboard.RefreshDeepSeekAsync();

        asked.Should().Equal(null, _history.Samples.Max(s => s.Timestamp));
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenNothingCanBeMeasured_KeepsNoHistory()
    {
        _values.DeepSeek.Set(DeepSeekPlace.Dashboard, DeepSeekRoute.Vercel, false);
        _values.DeepSeek.Set(DeepSeekPlace.Dashboard, DeepSeekRoute.OpenCode, true);
        _reader.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new DeepSeekUsage(Now, [new(DeepSeekRoute.OpenCode,
            DeepSeekSourceState.Available, true, null, null, [new(DeepSeekWindowKind.RecentTwoHours, Now.AddHours(-2), null, true, new(3, 1, 0, 0, 0, 0), null)])]));

        await _dashboard.RefreshDeepSeekAsync();

        _history.Count.Should().Be(0);
        DashboardContent.HasGraphs(_dashboard.GetSnapshot([], null).Providers.Single()).Should().BeFalse();
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenDeveloperMode_ReadsAndShowsNothing()
    {
        Reads(Now);
        await _dashboard.RefreshDeepSeekAsync();
        _values.DeveloperModeEnabled = true;

        await _dashboard.RefreshDeepSeekAsync();

        _dashboard.DeepSeek.Should().BeNull();
        _reader.Verify(r => r.GetAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenAnOlderReadFinishesLate_KeepsTheNewerOne()
    {
        var late = new TaskCompletionSource<DeepSeekUsage>();
        _reader.SetupSequence(r => r.GetAsync(It.IsAny<CancellationToken>())).Returns(late.Task).ReturnsAsync(Usage(Now));
        var first = _dashboard.RefreshDeepSeekAsync();
        await _dashboard.RefreshDeepSeekAsync();
        late.SetResult(Usage(Now.AddMinutes(-1)));
        await first;

        _dashboard.DeepSeek!.AsOfUtc.Should().Be(Now);
    }

    [TestMethod]
    public async Task RefreshDeepSeekAsync_WhenTheReadFails_KeepsTheLastReading()
    {
        _reader.SetupSequence(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Usage(Now)).ThrowsAsync(new IOException());
        await _dashboard.RefreshDeepSeekAsync();
        await _dashboard.RefreshDeepSeekAsync();

        _dashboard.DeepSeek!.AsOfUtc.Should().Be(Now);
    }

    private void Reads(DateTimeOffset at) => _reader.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Usage(at));

    private static DeepSeekUsage Usage(DateTimeOffset at) => new(at, Enum.GetValues<DeepSeekRoute>()
        .Select(route => new DeepSeekMeter(route, DeepSeekSourceState.Available, true, new(at, null, false), null, [])).ToList());
}
