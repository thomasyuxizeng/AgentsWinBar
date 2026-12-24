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

    private sealed class Reader(string provider, int percent) : INativeUsageClient, IRateLimitedUsageClient
    {
        public string ProviderId => provider;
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
    [DataRow("gemini")]
    [DataRow("claude")]
    public async Task GetAllUsageAsync_AdditionalAccount_SeparatesWindowsCacheAndCooldown(string provider)
    {
        var settings = new MockSettingsService();
        settings.SetProviders([new() { Id = provider, AdditionalAccounts = [Work] }]);
        settings.Settings.UsageSources[provider] = UsageSource.Native;
        var cache = new MockCacheService();
        var extra = new Reader(provider, 70);
        using var native = new NativeUsageService([new Reader(provider, 10)], NullLogger<NativeUsageService>.Instance, _ => extra);
        var service = new CodexBarService(new MockWslService(), cache, settings, new MockSampleDataLoader(),
            NullLogger<CodexBarService>.Instance, nativeUsage: native);
        var rows = await service.GetAllUsageAsync();
        rows.Select(r => r.Provider).Should().Equal(provider, $"{provider}:work");
        rows.Select(r => r.Session!.Percent).Should().Equal(10, 70);
        rows.Select(r => r.Weekly!.Percent).Should().Equal(11, 71);
        rows[1].ExtraWindows.Select(w => w.Window.Percent).Should().Equal(70, 71);
        cache.Get(provider)!.Session!.Percent.Should().Be(10);
        cache.Get($"{provider}:work")!.Session!.Percent.Should().Be(70);
        extra.RateLimitedUntil = DateTimeOffset.UtcNow.AddMinutes(5);
        service.GetRateLimitedUntil(provider).Should().BeNull();
        service.GetRateLimitedUntil($"{provider}:work").Should().Be(extra.RateLimitedUntil.Value.UtcDateTime);
        settings.Settings.Providers.Single().AdditionalAccounts.Clear();
        (await service.GetAllUsageAsync()).Should().ContainSingle();
        native.RateLimitedUntil($"{provider}:work").Should().BeNull();
    }

    [TestMethod]
    public async Task GetUsageStreamAsync_SameAccountIdUnderBothProviders_RefreshesOnlyRequestedAccounts()
    {
        var settings = new MockSettingsService();
        settings.SetProviders([new() { Id = "gemini", AdditionalAccounts = [Work] },
            new() { Id = "claude", AdditionalAccounts = [Work, Work with { Id = "pro", Home = Path.GetFullPath("pro") }] }]);
        var cache = new MockCacheService();
        using var native = new NativeUsageService([new Reader("gemini", 10), new Reader("claude", 20)],
            NullLogger<NativeUsageService>.Instance, file => new Reader(file.Provider, file.Key switch
            {
                "claude:work" => 40, "claude:pro" => 55, "gemini:work" => 70, _ => throw new AssertFailedException()
            }));
        var service = new CodexBarService(new MockWslService(), cache, settings, new MockSampleDataLoader(),
            NullLogger<CodexBarService>.Instance, nativeUsage: native);
        var rows = new List<UsageData>();
        await foreach (var row in service.GetUsageStreamAsync(["claude"])) rows.Add(row);
        rows.Select(r => r.Provider).Should().BeEquivalentTo("claude", "claude:work", "claude:pro");
        cache.Get("gemini:work").Should().BeNull();
        cache.Get("claude:work")!.Session!.Percent.Should().Be(40);
        cache.Get("claude:pro")!.Session!.Percent.Should().Be(55);
        (await service.GetAllUsageAsync()).Should().HaveCount(5);
        cache.Get("gemini:work")!.Session!.Percent.Should().Be(70);

        settings.Settings.Providers.Single(p => p.Id == "claude").AdditionalAccounts.Clear();
        (await service.GetAllUsageAsync()).Select(r => r.Provider).Should().BeEquivalentTo("gemini", "claude", "gemini:work");
        (await native.FetchUsageDtoAsync("claude:work")).Usage.Should().BeNull();
    }

    [TestMethod]
    [DataRow("claude")]
    [DataRow("gemini")]
    public void Normalize_OldSettingsAndInvalidAccounts_KeepProviderValidationSeparate(string provider)
    {
        var settings = JsonSerializer.Deserialize($$"""{"providers":[{"id":"{{provider}}"}]}""",
            AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();
        var config = settings.Providers.Single();
        config.AdditionalAccounts.Should().BeEmpty();
        config.StripAccountId.Should().BeNull();
        config.OverlayAccountId.Should().BeNull();
        config.AdditionalAccounts = [Work, Work, Work with { Id = "../invalid" }];
        config.StripAccountId = "missing";
        config.OverlayAccountId = "missing";
        settings.Normalize();
        settings.Providers.Single().AdditionalAccounts.Should().Equal(Work);
        settings.Providers.Single().StripAccountId.Should().BeNull();
        settings.Providers.Single().OverlayAccountId.Should().BeNull();
        ProviderConstants.IsValidProvider($"{provider}:work").Should().BeFalse();
        AccountKey.IsValidProvider("codex:work").Should().BeFalse();
        AccountKey.ValidateAndNormalize($"{provider.ToUpperInvariant()}:Work").Should().Be($"{provider}:work");
        AccountKey.IsValidProvider($"{provider}:work:extra").Should().BeFalse();
        AccountKey.IsValidProvider($"{provider}:").Should().BeFalse();
        AccountKey.IsValidProvider($"{provider}:../escape").Should().BeFalse();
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
            static int Percent(string key) => key switch { "gemini" => 11, "gemini:work" => 33, "claude" => 52, _ => 76 };
            var now = DateTime.UtcNow;
            foreach (var key in new[] { "gemini", "gemini:work", "claude", "claude:work" })
            {
                var data = new UsageData { Provider = key, FetchedAt = now, UsageFetchOutcome = FetchOutcome.Success,
                    Session = new() { ReportedPercent = Percent(key), WindowMinutes = 300, ResetAt = now.AddHours(1) } };
                cache.Set(key, data);
                store.Record(data, now).Should().Be(1);
            }
            await cache.SaveAsync();
            await persistence.SaveAsync(force: true);
            store = new();
            await Persistence().LoadAsync();
            cache = Cache();
            await cache.LoadAsync();
            foreach (var key in new[] { "gemini", "gemini:work", "claude", "claude:work" })
            {
                var expected = Percent(key);
                store.Get(key, "session").Single().UsedPercent.Should().Be(expected);
                cache.GetLastKnown(key)!.Session!.Percent.Should().Be(expected);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
