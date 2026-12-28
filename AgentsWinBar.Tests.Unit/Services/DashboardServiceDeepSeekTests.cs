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

    public DashboardServiceDeepSeekTests()
    {
        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Settings).Returns(_values);
        settings.SetupGet(s => s.SettingsFilePath).Returns(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "settings.json"));
        var history = new UsageHistoryStore();
        _dashboard = new(settings.Object, history, new(history, settings.Object, NullLogger<UsageHistoryPersistence>.Instance), new ActivityLog(),
            new Mock<ICodexBarService>().Object, NullLogger<DashboardService>.Instance, deepSeek: _reader.Object);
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
