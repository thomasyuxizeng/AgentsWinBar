using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services.Native;
using static AgentsWinBar.Tests.Unit.Services.Native.NativeTestSupport;

namespace AgentsWinBar.Tests.Unit.Services.Native;

[TestClass]
public class NativeUsageDtoMapperTests
{
    private static NativeUsageResult Gemini() => new()
    {
        Provider = "gemini",
        Source = "remote",
        Status = NativeUsageStatus.Ok,
        Primary = new(80, 300, Now.AddHours(3), "Resets in 3h 0m"),
        Secondary = new(39, 10080, Now.AddDays(4), "Resets in 4d 0h"),
        ExtraWindows =
        [
            new("antigravity-quota-summary-3p-5h", "Claude and GPT 5-hour", new(10, 300, Now.AddHours(3), null)),
            new("antigravity-quota-summary-3p-weekly", "Claude and GPT weekly", new(25, 10080, Now.AddDays(4), "Shared weekly quota"))
        ],
        UpdatedAt = Now
    };

    [TestMethod]
    public void ToDto_WhenGeminiReading_ParsesLikeShimOutput()
    {
        var usage = NativeUsageDtoMapper.ToDto(Gemini()).ToUsageData(Now.UtcDateTime);

        usage.Provider.Should().Be("gemini");
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Success);
        usage.Session!.Percent.Should().Be(80);
        usage.Session.WindowMinutes.Should().Be(300);
        usage.Session.ResetAt.Should().Be(Now.AddHours(3).UtcDateTime);
        usage.Weekly!.Percent.Should().Be(39);
        usage.ExtraWindows.Select(e => e.Title).Should().Equal("External 5-hour", "External weekly");
        usage.AuthRequired.Should().BeFalse();
        usage.Error.Should().BeNull();
        usage.UsageIsCached.Should().BeFalse();
    }

    [TestMethod]
    public void ToDto_WhenSignInExpiredWithoutReading_ReturnsQuietNonAuthError()
    {
        var result = new NativeUsageResult
        {
            Provider = "claude", Status = NativeUsageStatus.SignInExpired, Message = "Claude sign-in expired 12 minutes ago.",
            ExpiredFor = TimeSpan.FromMinutes(12)
        };

        var dto = NativeUsageDtoMapper.ToDto(result);
        var usage = dto.ToUsageData(Now.UtcDateTime);

        dto.AuthRequired.Should().BeFalse();
        dto.AuthError.Should().BeNull();
        dto.Error.GetProperty("kind").GetString().Should().Be("provider");
        dto.Error.TryGetProperty("code", out _).Should().BeFalse();
        dto.Error.GetProperty("message").GetString().Should().Be("Sign-in expired; waiting for the provider's own app to renew it");
        usage.AuthRequired.Should().BeFalse();
        usage.AuthMessage.Should().BeNull();
        usage.Error.Should().Be("Sign-in expired; waiting for the provider's own app to renew it");
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Failed);
        usage.HasUsage.Should().BeFalse();
    }

    [TestMethod]
    [DataRow("claude")]
    [DataRow("codex")]
    [DataRow("gemini")]
    public void ToDto_WhenSignInExpiredWithoutReading_DoesNotTripAuthFailureDetector(string provider)
    {
        var dto = NativeUsageDtoMapper.ToDto(new NativeUsageResult { Provider = provider, Status = NativeUsageStatus.SignInExpired, Message = "Sign-in expired" });

        var kind = dto.Error.GetProperty("kind").GetString();
        var message = dto.Error.GetProperty("message").GetString();

        AuthFailureDetector.IsAuthFailure(provider, null, kind, message).Should().BeFalse();
        AuthFailureDetector.IsAuthFailure(provider, null, null, NativeUsageDtoMapper.SignInExpiredMessage).Should().BeFalse();
    }

    [TestMethod]
    public void ToDto_WhenSignInExpiredWithReading_EmitsCachedRowWithoutErrorOrAuth()
    {
        var readingTime = Now.AddMinutes(-20);
        var expired = Gemini() with
        {
            Status = NativeUsageStatus.SignInExpired, Message = "Antigravity sign-in expired 5 minutes ago.", UpdatedAt = readingTime,
            Cached = true, CacheUpdatedAt = readingTime
        };

        var dto = NativeUsageDtoMapper.ToDto(expired);
        var usage = dto.ToUsageData(Now.UtcDateTime);

        dto.Cached.Should().BeTrue();
        dto.CacheUpdatedAt.Should().Be(readingTime.UtcDateTime);
        dto.AuthRequired.Should().BeFalse();
        dto.AuthError.Should().BeNull();
        dto.Error.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Undefined);
        usage.AuthRequired.Should().BeFalse();
        usage.Error.Should().BeNull();
        usage.UsageIsCached.Should().BeTrue();
        usage.Session!.Percent.Should().Be(80);
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Success);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ToDto_WhenSignInExpired_FlagsSignInExpiredWithoutAuthRequired(bool withReading)
    {
        var result = withReading
            ? Gemini() with { Status = NativeUsageStatus.SignInExpired, UpdatedAt = Now.AddMinutes(-7) }
            : new NativeUsageResult { Provider = "codex", Status = NativeUsageStatus.SignInExpired, Message = "Sign-in expired" };

        var dto = NativeUsageDtoMapper.ToDto(result);
        var usage = dto.ToUsageData(Now.UtcDateTime);

        dto.SignInExpired.Should().BeTrue();
        usage.SignInExpired.Should().BeTrue();
        usage.AuthRequired.Should().BeFalse();
        SignInStatus.Of(usage).Should().Be(SignInState.Expired);
    }

    [TestMethod]
    [DataRow(NativeUsageStatus.Ok)]
    [DataRow(NativeUsageStatus.SignInMissing)]
    [DataRow(NativeUsageStatus.Unauthorized)]
    [DataRow(NativeUsageStatus.Failed)]
    public void ToDto_WhenNotExpired_DoesNotFlagSignInExpired(NativeUsageStatus status)
    {
        var usage = NativeUsageDtoMapper.ToDto(Gemini() with { Status = status }).ToUsageData(Now.UtcDateTime);

        usage.SignInExpired.Should().BeFalse();
    }

    [TestMethod]
    public void ToUsageData_WhenAuthRequiredAndSignInExpired_SignedOutWins()
    {
        var usage = new UsageDataDto { Provider = "claude", AuthRequired = true, SignInExpired = true }.ToUsageData(Now.UtcDateTime);

        usage.AuthRequired.Should().BeTrue();
        usage.SignInExpired.Should().BeFalse();
    }

    [TestMethod]
    public void ToDto_WhenSignInExpiredWithReadingNotMarkedCached_StillEmitsCachedRowAtReadingTime()
    {
        var expired = Gemini() with { Status = NativeUsageStatus.SignInExpired, UpdatedAt = Now.AddMinutes(-7) };

        var dto = NativeUsageDtoMapper.ToDto(expired);

        dto.Cached.Should().BeTrue();
        dto.CacheUpdatedAt.Should().Be(Now.AddMinutes(-7).UtcDateTime);
        dto.AuthRequired.Should().BeFalse();
    }

    [TestMethod]
    [DataRow(NativeUsageStatus.SignInMissing, "Not signed in to Claude on Windows.")]
    [DataRow(NativeUsageStatus.Unauthorized, "Claude rejected the Windows sign-in (HTTP 401).")]
    public void ToDto_WhenSignedOutOrRejectedWithoutReading_FlagsAuthRequired(NativeUsageStatus status, string message)
    {
        var dto = NativeUsageDtoMapper.ToDto(new NativeUsageResult { Provider = "claude", Status = status, Message = message });
        var usage = dto.ToUsageData(Now.UtcDateTime);

        dto.AuthRequired.Should().BeTrue();
        dto.AuthError.Should().Be(message);
        dto.Error.GetProperty("kind").GetString().Should().Be("auth");
        usage.AuthRequired.Should().BeTrue();
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Failed);
        usage.HasUsage.Should().BeFalse();
    }

    [TestMethod]
    [DataRow(NativeUsageStatus.SignInMissing)]
    [DataRow(NativeUsageStatus.Unauthorized)]
    public void ToDto_WhenSignedOutOrRejectedWithCachedReading_KeepsReadingAndFlagsAuthRequired(NativeUsageStatus status)
    {
        var cached = Gemini() with { Status = status, Message = "Sign in again.", Cached = true, CacheUpdatedAt = Now };

        var dto = NativeUsageDtoMapper.ToDto(cached);

        dto.AuthRequired.Should().BeTrue();
        dto.AuthError.Should().Be("Sign in again.");
        dto.Usage.Should().NotBeNull();
        dto.Cached.Should().BeTrue();
    }

    [TestMethod]
    public void ToDto_WhenRateLimitedWithCachedReading_ShowsCachedReadingWithoutError()
    {
        var cached = Gemini() with { Provider = "claude", Source = "oauth", Status = NativeUsageStatus.RateLimited, Cached = true, CacheUpdatedAt = Now, HttpStatus = 429 };

        var usage = NativeUsageDtoMapper.ToDto(cached).ToUsageData(Now.AddMinutes(12).UtcDateTime);

        usage.UsageIsCached.Should().BeTrue();
        usage.Error.Should().BeNull();
        usage.AuthRequired.Should().BeFalse();
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Success);
    }

    [TestMethod]
    public void ToDto_WhenRateLimitedWithoutReading_ReturnsCliStyleError()
    {
        var result = new NativeUsageResult { Provider = "claude", Status = NativeUsageStatus.RateLimited, HttpStatus = 429, Message = "Claude usage is rate limited right now; retrying shortly." };

        var dto = NativeUsageDtoMapper.ToDto(result);
        var usage = dto.ToUsageData(Now.UtcDateTime);

        dto.Error.GetProperty("code").GetInt32().Should().Be(429);
        dto.Error.GetProperty("kind").GetString().Should().Be("provider");
        usage.Error.Should().Contain("rate limited");
        usage.AuthRequired.Should().BeFalse();
        usage.UsageFetchOutcome.Should().Be(FetchOutcome.Failed);
    }

    [TestMethod]
    public void ToDto_WhenProviderInvalid_Throws()
    {
        var act = () => NativeUsageDtoMapper.ToDto(new NativeUsageResult { Provider = "evil; rm -rf" });

        act.Should().Throw<ArgumentException>();
    }

    // Review finding 20.3: an absurd percentage cannot wrap the whole-number copy into a negative value.
    [TestMethod]
    public void ToUsageWindow_WhenUsedPercentExceedsIntRange_DoesNotWrapNegative()
    {
        var window = new UsageWindowDto { UsedPercent = 1e20, WindowMinutes = 300 }.ToUsageWindow()!;

        window.Used.Should().BeGreaterThanOrEqualTo(0);
        window.Percent.Should().Be(1e20);
    }

    [TestMethod]
    public void ToDto_WhenResetHasSubSecondJitter_RoundsToTheNearestSecond()
    {
        var reset = Now.AddHours(3);
        var early = Gemini() with { Primary = new(80, 300, reset.AddMilliseconds(-112), null) };
        var late = Gemini() with { Primary = new(80, 300, reset.AddMilliseconds(422), null) };

        NativeUsageDtoMapper.ToDto(early).Usage!.Primary!.ResetsAt.Should().Be(reset.UtcDateTime);
        NativeUsageDtoMapper.ToDto(late).Usage!.Primary!.ResetsAt.Should().Be(reset.UtcDateTime);
        NativeUsageDtoMapper.ToDto(Gemini()).Usage!.Secondary!.ResetsAt.Should().Be(Now.AddDays(4).UtcDateTime);
    }

    [TestMethod]
    public void ToDto_WhenLimitsAreKnown_KeepsThemThroughTheJson()
    {
        var result = Gemini() with
        {
            BankedResets = new() { Items = [new(BankedResetKind.Session, 2, Now.AddDays(3).UtcDateTime)] },
            SpendLimit = new() { Kind = SpendLimitKind.MonthlyCredits, UsedPercent = 24, Used = 1240, Limit = 5000, ResetsAtUtc = Now.AddDays(3).UtcDateTime }
        };

        var typed = NativeUsageDtoMapper.ToDto(result).ToUsageData(Now.UtcDateTime);
        var json = System.Text.Json.JsonSerializer.Deserialize(NativeUsageService.Serialize(result), AppJsonSerializerContext.Default.ListUsageDataDto)!
            .Single().ToUsageData(Now.UtcDateTime);

        foreach (var usage in new[] { typed, json })
        {
            usage.BankedResets.Should().Be(result.BankedResets);
            usage.SpendLimit.Should().Be(result.SpendLimit);
        }
        var unknown = NativeUsageDtoMapper.ToDto(Gemini()).ToUsageData(Now.UtcDateTime);
        unknown.BankedResets.Should().BeNull();
        unknown.SpendLimit.Should().BeNull();
    }
}
