using System.Text.Json;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.Services.Native;
using AgentsWinBar.Tests.Unit.Mocks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentsWinBar.Tests.Unit.Services;

[TestClass]
public class AccountUsageTests
{
    private static readonly ProviderAccount Work = new("work", "Work", @"C:\profiles\work");

    private sealed class Reader(int percent) : INativeUsageClient, IRateLimitedUsageClient
    {
        public string ProviderId => "gemini";
        public DateTimeOffset? RateLimitedUntil { get; set; }
        public Task<NativeUsageResult> FetchAsync(CancellationToken ct = default)
        {
            var session = new NativeUsageWindow(percent, 300, DateTimeOffset.UtcNow.AddHours(2), null);
            var weekly = session with { WindowMinutes = 10080, UsedPercent = percent + 1 };
            return Task.FromResult(new NativeUsageResult
            {
                Provider = ProviderId, Status = NativeUsageStatus.Ok, UpdatedAt = DateTimeOffset.UtcNow,
                Primary = session, Secondary = weekly,
                ExtraWindows = [new("claude-5h", "Claude/GPT 5-hour", session), new("claude-weekly", "Claude/GPT weekly", weekly)]
            });
        }
    }

    [TestMethod]
    public async Task GetAllUsageAsync_AdditionalAccount_SeparatesWindowsCacheAndCooldown()
    {
        var settings = new MockSettingsService();
        settings.SetProviders([new() { Id = "gemini", AdditionalAccounts = [Work] }]);
        settings.Settings.UsageSources["gemini"] = UsageSource.Native;
        var cache = new MockCacheService();
        var extra = new Reader(70);
        using var native = new NativeUsageService([new Reader(10)], NullLogger<NativeUsageService>.Instance, _ => extra);
        var service = new CodexBarService(new MockWslService(), cache, settings, new MockSampleDataLoader(),
            NullLogger<CodexBarService>.Instance, nativeUsage: native);
        var rows = await service.GetAllUsageAsync();
        rows.Select(r => r.Provider).Should().Equal("gemini", "gemini:work");
        rows.Select(r => r.Session!.Percent).Should().Equal(10, 70);
        rows.Select(r => r.Weekly!.Percent).Should().Equal(11, 71);
        rows[1].ExtraWindows.Select(w => w.Window.Percent).Should().Equal(70, 71);
        cache.Get("gemini")!.Session!.Percent.Should().Be(10);
        cache.Get("gemini:work")!.Session!.Percent.Should().Be(70);
        extra.RateLimitedUntil = DateTimeOffset.UtcNow.AddMinutes(5);
        service.GetRateLimitedUntil("gemini").Should().BeNull();
        service.GetRateLimitedUntil("gemini:work").Should().Be(extra.RateLimitedUntil.Value.UtcDateTime);
        settings.Settings.Providers.Single().AdditionalAccounts.Clear();
        (await service.GetAllUsageAsync()).Should().ContainSingle();
        native.RateLimitedUntil("gemini:work").Should().BeNull();
    }

    [TestMethod]
    public void Normalize_OldSettingsAndInvalidAccounts_KeepProviderValidationSeparate()
    {
        var settings = JsonSerializer.Deserialize("""{"providers":[{"id":"gemini"}]}""",
            AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();
        var config = settings.Providers.Single();
        config.AdditionalAccounts.Should().BeEmpty();
        config.CompactAccountId.Should().BeNull();
        config.AdditionalAccounts = [Work, Work, Work with { Id = "../invalid" }];
        config.CompactAccountId = "missing";
        settings.Normalize();
        settings.Providers.Single().AdditionalAccounts.Should().Equal(Work);
        settings.Providers.Single().CompactAccountId.Should().BeNull();
        ProviderConstants.IsValidProvider("gemini:work").Should().BeFalse();
        AccountKey.IsValidProvider("codex:work").Should().BeFalse();
        var json = JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings);
        JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!
            .Providers.Single().AdditionalAccounts.Should().Equal(Work);
    }

    [TestMethod]
    public async Task SaveAsync_MainAndFileAccount_ReloadsBothHistoryAndCache()
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(Guid.NewGuid().ToString("N")));
        try
        {
            var settings = new Mock<ISettingsService>();
            settings.SetupGet(s => s.SettingsFilePath).Returns(Path.Combine(root.FullName, "settings.json"));
            settings.SetupGet(s => s.Settings).Returns(AppSettings.GetDefaults());
            var store = new UsageHistoryStore();
            UsageHistoryPersistence Persistence() => new(store, settings.Object, NullLogger<UsageHistoryPersistence>.Instance);
            CacheService Cache() => new(NullLogger<CacheService>.Instance, cachePath: Path.Combine(root.FullName, "cache.json"));
            var persistence = Persistence();
            await persistence.LoadAsync();
            var cache = Cache();
            var now = DateTime.UtcNow;
            foreach (var key in new[] { "gemini", "gemini:work" })
            {
                var data = new UsageData { Provider = key, FetchedAt = now, UsageFetchOutcome = FetchOutcome.Success,
                    Session = new() { ReportedPercent = key == "gemini" ? 11 : 33, WindowMinutes = 300, ResetAt = now.AddHours(1) } };
                cache.Set(key, data);
                store.Record(data, now).Should().Be(1);
            }
            await cache.SaveAsync();
            await persistence.SaveAsync(force: true);
            store = new();
            await Persistence().LoadAsync();
            cache = Cache();
            await cache.LoadAsync();
            foreach (var key in new[] { "gemini", "gemini:work" })
            {
                var expected = key == "gemini" ? 11 : 33;
                store.Get(key, "session").Single().UsedPercent.Should().Be(expected);
                cache.GetLastKnown(key)!.Session!.Percent.Should().Be(expected);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
