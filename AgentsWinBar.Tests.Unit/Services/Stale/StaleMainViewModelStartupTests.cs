using System.Runtime.CompilerServices;
using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentsWinBar.Tests.Unit.Services.Stale;

[TestClass]
public class StaleMainViewModelStartupTests
{
    private readonly Mock<ICodexBarService> _usage = new();
    private readonly Mock<ISettingsService> _settings = new();
    private readonly UsageHistoryStore _history = new();
    private readonly ActivityLog _activity = new();
    private readonly Mock<IToastNotifier> _toast = new();
    private readonly Mock<TimeProvider> _clock = new();
    private readonly Mock<ICacheService> _cache = new();
    private readonly Mock<ISetupMemoService> _memo = new();
    private readonly Mock<ISessionStateSource> _session = new();
    private AppSettings _values = null!;
    private UsageHistoryPersistence _persistence = null!;
    private MainViewModel _viewModel = null!;
    private string _directory = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "cbw-stale-mvm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _values = AppSettings.GetDefaults();
        _values.RefreshIntervalSeconds = 86400; // prevent periodic timer firing
        _values.AlertsEnabled = false;
        _values.Providers = [
            new() { Id = "claude", IsEnabled = true, Order = 0 },
            new() { Id = "codex", IsEnabled = true, Order = 1 }
        ];
        _settings.SetupGet(s => s.Settings).Returns(_values);
        _settings.SetupGet(s => s.SettingsFilePath).Returns(Path.Combine(_directory, "settings.json"));
        _clock.Setup(c => c.GetUtcNow()).Returns(() => DateTimeOffset.UtcNow);
        _session.SetupGet(s => s.IsLocked).Returns(false);
        _persistence = new(_history, _settings.Object, NullLogger<UsageHistoryPersistence>.Instance, _clock.Object);
        _usage.Setup(s => s.GetCostsAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<string> _, bool _, CancellationToken _) => EmptyCostStream());

        _viewModel = new(_usage.Object, _settings.Object, new UsageAlertEvaluator(), _toast.Object,
            NullLogger<MainViewModel>.Instance, _history, _persistence, _activity, _session.Object, _cache.Object, _memo.Object);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _viewModel.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static async IAsyncEnumerable<(string Provider, CostData? Cost)> EmptyCostStream()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static async IAsyncEnumerable<UsageData> DelayedUsageStream(Task gate, IEnumerable<UsageData> items,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await gate;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    private static UsageData SampleData(string provider, double percent, DateTime fetchedAt) => new()
    {
        Provider = provider,
        FetchedAt = fetchedAt,
        Session = new UsageWindow { ReportedPercent = percent, WindowMinutes = 300, ResetAt = fetchedAt.AddHours(2) }
    };

    [TestMethod]
    [DataRow(-8, false)]
    [DataRow(-1, true)]
    public void RestoreLastKnownUsage_StatusAge_ExpiresIndependentlyAndMarksRetainedStatusStale(int days, bool retained)
    {
        var now = DateTime.UtcNow;
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 42, now.AddHours(-1)) with
        { ServiceStatus = new() { Indicator = ProviderStatusIndicator.Major }, LastSuccessfulStatusFetch = now.AddDays(days) });
        _viewModel.RestoreLastKnownUsage();
        var restored = _viewModel.Providers.Single(p => p.Provider == "claude");
        restored.Session!.Percent.Should().Be(42);
        (restored.ServiceStatus != null).Should().Be(retained);
        restored.StatusIsStale.Should().Be(retained);
        restored.LastSuccessfulStatusFetch.Should().Be(retained ? now.AddDays(days) : null);
    }

    [TestMethod]
    public void RestoreLastKnownUsage_StatusOnlyCacheAndUsageHistory_RestoresStatusWithoutUsageFromHistory()
    {
        var now = DateTime.UtcNow;
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(new UsageData { Provider = "claude", FetchedAt = now.AddDays(-8),
            ServiceStatus = new() { Indicator = ProviderStatusIndicator.Minor }, LastSuccessfulStatusFetch = now.AddHours(-1) });
        _history.Add(new() { Provider = "claude", WindowKey = "session", UsedPercent = 42, Timestamp = now.AddHours(-2) }, now);
        _viewModel.RestoreLastKnownUsage();
        var restored = _viewModel.Providers.Single(p => p.Provider == "claude");
        restored.HasUsage.Should().BeFalse();
        restored.Session.Should().BeNull();
        restored.ServiceStatus!.Indicator.Should().Be(ProviderStatusIndicator.Minor);
        restored.StatusIsStale.Should().BeTrue();
        restored.LastSuccessfulStatusFetch.Should().Be(now.AddHours(-1));
        restored.LastSuccessfulFetch.Should().BeNull();
    }

    [TestMethod]
    public void RestoreLastKnownUsage_StatusOnlyWithoutHistory_RestoresStatusWithoutUsage()
    {
        var now = DateTime.UtcNow;
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(new UsageData { Provider = "claude", FetchedAt = now.AddDays(-8),
            ServiceStatus = new() { Indicator = ProviderStatusIndicator.Minor }, LastSuccessfulStatusFetch = now.AddHours(-1) });
        _viewModel.RestoreLastKnownUsage();
        var restored = _viewModel.Providers.Single(p => p.Provider == "claude");
        restored.HasUsage.Should().BeFalse(); restored.UsageIsStale.Should().BeFalse();
        restored.LastSuccessfulFetch.Should().BeNull();
        restored.ServiceStatus.Should().NotBeNull(); restored.StatusIsStale.Should().BeTrue();
    }

    [TestMethod]
    public async Task StartAsync_WhenCacheHasUsage_RestoresCacheBeforeFirstFetchFinishes()
    {
        var pastTime = DateTime.UtcNow.AddHours(-1);
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 55, pastTime));
        _cache.Setup(c => c.GetLastKnown("codex")).Returns(SampleData("codex", 75, pastTime));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [SampleData("claude", 60, DateTime.UtcNow)], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            // Before gate completes, ViewModel should have restored the stale cache
            _viewModel.Providers.Should().HaveCount(2);
            var claude = _viewModel.Providers.First(p => p.Provider == "claude");
            claude.Session!.Percent.Should().Be(55);
            claude.UsageIsStale.Should().BeTrue();
            claude.LastSuccessfulFetch.Should().Be(pastTime);

            var codex = _viewModel.Providers.First(p => p.Provider == "codex");
            codex.Session!.Percent.Should().Be(75);
            codex.UsageIsStale.Should().BeTrue();
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }

        // After fetch completes, claude is updated
        _viewModel.Providers.First(p => p.Provider == "claude").Session!.Percent.Should().Be(60);
    }

    [TestMethod]
    public async Task StartAsync_WhenCacheHasUsage_MarksRestoredReadingAsAwaitingFirstRefreshUntilItsResultArrives()
    {
        var pastTime = DateTime.UtcNow.AddHours(-1);
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 55, pastTime));
        _cache.Setup(c => c.GetLastKnown("codex")).Returns(SampleData("codex", 75, pastTime));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [SampleData("claude", 60, DateTime.UtcNow)], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            // The restored readings are stale for the dashboard, but the card and strip hold their marker back
            _viewModel.Providers.Should().OnlyContain(p => p.UsageIsStale && p.UsageAwaitsFirstRefresh);
            _viewModel.Providers.Should().OnlyContain(p => !UsageStaleness.IsOld(p));
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }

        // The refreshed provider is a new item; codex got no answer, so it still waits
        _viewModel.Providers.First(p => p.Provider == "claude").UsageAwaitsFirstRefresh.Should().BeFalse();
        _viewModel.Providers.First(p => p.Provider == "codex").UsageAwaitsFirstRefresh.Should().BeTrue();
    }

    [TestMethod]
    public async Task StartAsync_WhenFirstRefreshAnswersWithStaleReading_ShowsTheMarker()
    {
        var pastTime = DateTime.UtcNow.AddHours(-19);
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 80, pastTime));
        _cache.Setup(c => c.GetLastKnown("codex")).Returns((UsageData?)null);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(Task.CompletedTask, [
                SampleData("claude", 80, DateTime.UtcNow) with { UsageIsStale = true, SignInExpired = true, LastSuccessfulFetch = pastTime }
            ], ct));

        await _viewModel.StartAsync();

        UsageStaleness.IsOld(_viewModel.Providers.First(p => p.Provider == "claude")).Should().BeTrue();
    }

    [TestMethod]
    public async Task StartAsync_WhenCacheHasNoUsageButHistoryExists_DoesNotRestoreFromHistory()
    {
        var pastTime = DateTime.UtcNow.AddMinutes(-30);
        // Cache has no usage reading
        _cache.Setup(c => c.GetLastKnown("claude")).Returns((UsageData?)null);
        _cache.Setup(c => c.GetLastKnown("codex")).Returns((UsageData?)null);

        // History has observations
        _history.Add(new() { Provider = "claude", WindowKey = "session", UsedPercent = 44, Timestamp = pastTime }, DateTime.UtcNow);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            var claude = _viewModel.Providers.First(p => p.Provider == "claude");
            claude.HasUsage.Should().BeFalse();
            claude.Session.Should().BeNull();
            claude.UsageIsStale.Should().BeFalse();
            claude.LastSuccessfulFetch.Should().BeNull();
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }
    }

    [TestMethod]
    public async Task StartAsync_WhenBothCacheAndHistoryExist_CacheTakesPrecedenceOverHistory()
    {
        var cacheTime = DateTime.UtcNow.AddHours(-1);
        var historyTime = DateTime.UtcNow.AddHours(-3);

        // Cache has 80%
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 80, cacheTime));
        // History has 20%
        _history.Add(new() { Provider = "claude", WindowKey = "session", UsedPercent = 20, Timestamp = historyTime }, DateTime.UtcNow);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            var claude = _viewModel.Providers.First(p => p.Provider == "claude");
            // Cache value 80% wins over history value 20%
            claude.Session!.Percent.Should().Be(80);
            claude.UsageIsStale.Should().BeTrue();
            claude.LastSuccessfulFetch.Should().Be(cacheTime);
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }
    }

    [TestMethod]
    public async Task StartAsync_WhenNothingCachedAndNoHistory_ProvidersRemainEmptyUntilFetchCompletes()
    {
        _cache.Setup(c => c.GetLastKnown(It.IsAny<string>())).Returns((UsageData?)null);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            // Initial check: Providers has not loaded any stale readings (all empty/loading placeholders)
            _viewModel.Providers.Should().AllSatisfy(p => p.HasUsage.Should().BeFalse());
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }
    }

    [TestMethod]
    public async Task StartAsync_WhenProviderIsDisabled_DoesNotRestoreDisabledProvider()
    {
        // Disable codex
        _values.Providers = [
            new() { Id = "claude", IsEnabled = true, Order = 0 },
            new() { Id = "codex", IsEnabled = false, Order = 1 }
        ];

        var pastTime = DateTime.UtcNow.AddHours(-1);
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 50, pastTime));
        _cache.Setup(c => c.GetLastKnown("codex")).Returns(SampleData("codex", 90, pastTime));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(gate.Task, [], ct));

        var startTask = _viewModel.StartAsync();
        try
        {
            _viewModel.Providers.Should().ContainSingle(p => p.Provider == "claude");
            _viewModel.Providers.Any(p => p.Provider == "codex").Should().BeFalse();
        }
        finally
        {
            gate.SetResult();
            await startTask;
        }
    }

    [TestMethod]
    public async Task Refresh_WhenProviderRemovedAndReAdded_RetainsAndRestoresCache()
    {
        var cacheTime = DateTime.UtcNow.AddHours(-1);
        _cache.Setup(c => c.GetLastKnown("claude")).Returns(SampleData("claude", 60, cacheTime));
        _cache.Setup(c => c.GetLastKnown("codex")).Returns(SampleData("codex", 70, cacheTime));

        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(Task.CompletedTask, [
                SampleData("claude", 60, cacheTime) with { UsageIsStale = true }
            ], ct));

        await _viewModel.StartAsync();
        _viewModel.Providers.Should().HaveCount(2);

        // Remove codex
        _values.Providers = [new() { Id = "claude", IsEnabled = true, Order = 0 }];
        await _viewModel.RefreshCommand.ExecuteAsync(null);
        _viewModel.Providers.Should().ContainSingle(p => p.Provider == "claude");

        // Re-add codex
        _values.Providers = [
            new() { Id = "claude", IsEnabled = true, Order = 0 },
            new() { Id = "codex", IsEnabled = true, Order = 1 }
        ];
        _usage.Setup(s => s.GetAllUsageStreamAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => DelayedUsageStream(Task.CompletedTask, [
                SampleData("claude", 60, cacheTime) with { UsageIsStale = true },
                SampleData("codex", 70, cacheTime) with { UsageIsStale = true }
            ], ct));

        await _viewModel.RefreshCommand.ExecuteAsync(null);
        _viewModel.Providers.Should().HaveCount(2);
        _viewModel.Providers.First(p => p.Provider == "codex").Session!.Percent.Should().Be(70);
    }
}
