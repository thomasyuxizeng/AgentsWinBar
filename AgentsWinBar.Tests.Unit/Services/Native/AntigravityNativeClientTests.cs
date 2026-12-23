using System.Net;
using AwesomeAssertions;
using AgentsWinBar.Services.Native;
using static AgentsWinBar.Tests.Unit.Services.Native.NativeTestSupport;

namespace AgentsWinBar.Tests.Unit.Services.Native;

[TestClass]
public class AntigravityNativeClientTests
{
    private const string SyntheticAccess = "synthetic-antigravity-access-token";
    private const string LoadCodeAssistJson = """
        {"currentTier": {"id": "free-tier", "name": "Antigravity Free"}, "allowedTiers": [{"id": "free-tier", "isDefault": true}],
         "cloudaicompanionProject": "synthetic-project-123", "gcpManaged": false}
        """;

    // Recorded shape of retrieveUserQuotaSummary (as upstream's fixtures and the CLI report), synthetic values.
    private const string SummaryJson = """
        {
          "groups": [
            {"displayName": "Claude and GPT models", "buckets": [
              {"bucketId": "3p-weekly", "window": "weekly", "remainingFraction": 0.75, "resetTime": "2026-11-30T00:00:00Z",
               "description": "Shared weekly quota for Claude and GPT models in Antigravity, resets every Sunday."},
              {"bucketId": "3p-5h", "window": "5h", "remainingFraction": 0.9, "resetTime": "2026-11-25T09:00:00Z"}
            ]},
            {"displayName": "Gemini models", "buckets": [
              {"bucketId": "gemini-weekly", "window": "weekly", "remainingFraction": 0.61, "resetTime": "2026-11-29T06:00:00Z"},
              {"bucketId": "gemini-5h", "window": "5h", "remainingFraction": 0.2, "resetTime": "2026-11-25T09:38:00.123456789Z"}
            ]}
          ]
        }
        """;

    private static string Blob(DateTimeOffset expiry, string access = SyntheticAccess) => $$"""
        {"token": {"access_token": "{{access}}", "token_type": "Bearer", "refresh_token": "synthetic-refresh",
                   "expiry": "{{expiry.ToOffset(TimeSpan.FromHours(11)):yyyy-MM-ddTHH:mm:ss}}.123456789+11:00", "expires_in": 3599},
         "auth_method": "consumer", "id_token_email": "someone@gmail.com", "writer_id": "synthetic-writer"}
        """;

    private static (AntigravityNativeClient Client, RecordingHandler Handler) Create(string? blob, Func<HttpRequestMessage, HttpResponseMessage>? respond = null,
        AntigravityNativeOptions? options = null, TimeProvider? clock = null)
    {
        var handler = new RecordingHandler(respond ?? Default);
        var client = new AntigravityNativeClient(handler.Client(), new ListLogger<AntigravityNativeClient>(), new FakeCredentialSource(blob),
            options, clock ?? new TestClock(Now));
        return (client, handler);
    }

    private static HttpResponseMessage Default(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/v1internal:loadCodeAssist" => Json(LoadCodeAssistJson),
        "/v1internal:retrieveUserQuotaSummary" => Json(SummaryJson),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound)
    };

    [TestMethod]
    public async Task FetchAsync_WhenSignInIsMissingThenExpires_WarnsOncePerStateAndRecovers()
    {
        var source = new FakeCredentialSource(null);
        var logger = new ListLogger<AntigravityNativeClient>();
        var clock = new TestClock(Now);
        using var http = new RecordingHandler(Default).Client();
        var client = new AntigravityNativeClient(http, logger, source, clock: clock);
        await client.FetchAsync();
        await client.FetchAsync();

        clock.Now = Now.AddMinutes(5);
        source.Json = Blob(Now);
        await client.FetchAsync();
        await client.FetchAsync();
        logger.Warnings.Should().HaveCount(2).And.StartWith("gemini native sign-in is missing");
        logger.Warnings.Last().Should().StartWith("gemini native sign-in expired ");

        clock.Now = Now.AddMinutes(10);
        source.Json = Blob(Now.AddHours(1));
        await client.FetchAsync();

        logger.Warnings.Should().HaveCount(3).And.EndWith("gemini native usage recovered after 00:10:00");
    }

    [TestMethod]
    public async Task FetchAsync_AdditionalAccount_KeepsFailureLogHoldAndLastGoodIndependent()
    {
        var main = Create(Blob(Now.AddHours(1))).Client;
        var extra = Create(Blob(Now.AddHours(1)), _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)).Client;
        using var service = new NativeUsageService([main],
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NativeUsageService>.Instance, _ => extra);
        service.ConfigureAccounts([new("gemini", new("work", "Work", Path.GetFullPath("work")))]);
        (await main.FetchAsync()).HasUsage.Should().BeTrue();
        var limited = await extra.FetchAsync();
        limited.HasUsage.Should().BeFalse();
        limited.Status.Should().Be(NativeUsageStatus.RateLimited);
        service.RateLimitedUntil("gemini").Should().BeNull();
        service.RateLimitedUntil("gemini:work").Should().NotBeNull();
        service.GetFailureLog("gemini:work").Should().NotBeNull().And.NotBeSameAs(service.GetFailureLog("gemini"));
        (await extra.FetchAsync()).NetworkCalls.Should().Be(0);
    }

    [TestMethod]
    public async Task FetchAsync_WhenSummaryReturned_ReshapesLikeTheShim()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        result.Provider.Should().Be("gemini");
        result.NetworkCalls.Should().Be(2);
        result.Primary!.UsedPercent.Should().BeApproximately(80, 1e-9);
        result.Primary.WindowMinutes.Should().Be(300);
        result.Primary.ResetsAt.Should().Be(new DateTimeOffset(2026, 11, 25, 9, 38, 0, 123, TimeSpan.Zero).AddTicks(4567));
        result.Primary.ResetDescription.Should().Be("Resets in 3h 38m");
        result.Secondary!.UsedPercent.Should().BeApproximately(39, 1e-9);
        result.Secondary.WindowMinutes.Should().Be(10080);
        result.Secondary.ResetDescription.Should().Be("Resets in 4d 0h");
        result.ExtraWindows.Select(e => (e.Id, e.Title)).Should().Equal(
            ("antigravity-quota-summary-3p-5h", "Claude and GPT 5-hour"),
            ("antigravity-quota-summary-3p-weekly", "Claude and GPT weekly"));
        result.ExtraWindows[0].Window.UsedPercent.Should().BeApproximately(10, 1e-9);
        result.ExtraWindows[1].Window.ResetDescription.Should().StartWith("Shared weekly quota");
        result.LoginMethod.Should().BeNull("upstream drops the Free label when a 5-hour window is reported");
        handler.Bodies[1].Should().Be("""{"project":"synthetic-project-123"}""");
    }

    [TestMethod]
    public async Task FetchAsync_WhenCalled_SendsPinnedClientIdentity()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)));

        await client.FetchAsync();

        handler.Requests.Select(r => r.RequestUri!.ToString()).Should().Equal(
            "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist",
            "https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary");
        handler.Requests.Should().AllSatisfy(r =>
        {
            r.Method.Should().Be(HttpMethod.Post);
            r.Headers.UserAgent.ToString().Should().MatchRegex(@"^antigravity/hub/\d+\.\d+\.\d+ linux/amd64$");
            var version = Version.Parse(r.Headers.UserAgent.ToString().Split('/')[2].Split(' ')[0]);
            version.Should().BeGreaterThanOrEqualTo(AntigravityNativeClient.MinimumHubVersion);
            r.Headers.Authorization!.Parameter.Should().Be(SyntheticAccess);
        });
        handler.Bodies[0].Should().Be("""{"metadata":{"ideType":"ANTIGRAVITY","platform":"PLATFORM_UNSPECIFIED","pluginType":"GEMINI"}}""");
    }

    [TestMethod]
    public async Task FetchAsync_WhenTokenExpired_ReturnsSignInExpiredWithoutCalling()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(-6)));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.SignInExpired);
        result.ExpiredFor!.Value.TotalMinutes.Should().BeApproximately(6, 0.01);
        // The blob's expiry carries a .123 s fraction, so 5 min 59.9 s have passed: reported as "5 minutes".
        result.Message.Should().Contain("5 minutes ago").And.NotContain(SyntheticAccess);
        result.NetworkCalls.Should().Be(0);
        handler.Requests.Should().BeEmpty();
    }

    [TestMethod]
    public async Task FetchAsync_WhenRenewalDisabledAndTokenWithinSafetyWindow_ReadsUsage()
    {
        var (client, handler) = Create(Blob(Now.AddSeconds(30)));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        result.ExpiredFor.Should().BeNull();
        handler.Requests.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task FetchAsync_WhenNoCredential_ReturnsSignInMissing()
    {
        var (client, handler) = Create(null);

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.SignInMissing);
        handler.Requests.Should().BeEmpty();
    }

    [TestMethod]
    public void Options_WhenInspected_HasNoRefreshSwitch() =>
        typeof(AntigravityNativeOptions).GetProperty("AllowInMemoryRefresh").Should().BeNull("the opt-in Google token refresh was removed");

    [TestMethod]
    public async Task FetchAsync_WhenTokenExpiredAfterGoodReading_ServesLastGoodReadingAsCached()
    {
        var clock = new TestClock(Now);
        var (client, handler) = Create(Blob(Now.AddMinutes(30)), clock: clock);
        await client.FetchAsync();

        clock.Now = Now.AddMinutes(45);
        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.SignInExpired);
        result.Cached.Should().BeTrue();
        result.CacheUpdatedAt.Should().Be(Now);
        result.Primary!.UsedPercent.Should().BeApproximately(80, 1e-9);
        result.ExpiredFor.Should().NotBeNull();
        result.NetworkCalls.Should().Be(0);
        handler.Requests.Should().HaveCount(2, "the expired read makes no call");
    }

    [TestMethod]
    [DataRow(HttpStatusCode.InternalServerError, NativeUsageStatus.Failed)]
    [DataRow(HttpStatusCode.BadGateway, NativeUsageStatus.Failed)]
    [DataRow(HttpStatusCode.TooManyRequests, NativeUsageStatus.RateLimited)]
    public async Task FetchAsync_WhenTransientHttpFailureAfterGoodReading_ServesLastGoodReadingAsCached(HttpStatusCode status, NativeUsageStatus expected)
    {
        var failing = false;
        var clock = new TestClock(Now);
        var (client, _) = Create(Blob(Now.AddHours(12)), request => failing ? new HttpResponseMessage(status) : Default(request), clock: clock);
        await client.FetchAsync();

        failing = true;
        clock.Now = Now.AddMinutes(1);
        var result = await client.FetchAsync();

        result.Status.Should().Be(expected);
        result.HttpStatus.Should().Be((int)status);
        result.Cached.Should().BeTrue();
        result.CacheUpdatedAt.Should().Be(Now);
        result.Primary!.UsedPercent.Should().BeApproximately(80, 1e-9);
        result.Secondary!.UsedPercent.Should().BeApproximately(39, 1e-9);
    }

    [TestMethod]
    [DataRow("loadCodeAssist", 1)]
    [DataRow("retrieveUserQuotaSummary", 2)]
    [DataRow("fetchAvailableModels", 3)]
    public async Task FetchAsync_WhenAnyEndpointRateLimits_HoldsAllRequests(string step, int calls)
    {
        var clock = new TestClock(Now);
        var limited = false;
        var (client, handler) = Create(Blob(Now.AddHours(12)), request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (limited && path.EndsWith(":" + step, StringComparison.Ordinal))
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.TryAddWithoutValidation("Retry-After", "120");
                return response;
            }
            return limited && calls == 3 && path.EndsWith(":retrieveUserQuotaSummary", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound) : Default(request);
        }, clock: clock);
        var good = await client.FetchAsync();
        limited = true;
        var rateLimited = await client.FetchAsync();

        rateLimited.NetworkCalls.Should().Be(calls);
        clock.Now = Now.AddSeconds(119);
        limited = false;
        var held = await client.FetchAsync();

        held.NetworkCalls.Should().Be(0);
        handler.Requests.Should().HaveCount(2 + calls);
        held.Cached.Should().BeTrue();
        held.Primary!.UsedPercent.Should().Be(good.Primary!.UsedPercent);
        held.RetryAfter.Should().Be(Now.AddSeconds(120));
        rateLimited.RetryAfter.Should().Be(held.RetryAfter);
        clock.Now = Now.AddSeconds(120);
        (await client.FetchAsync()).Status.Should().Be(NativeUsageStatus.Ok);
        handler.Requests.Should().HaveCount(4 + calls);
    }

    [TestMethod]
    public async Task FetchAsync_WhenSignInChangesDuringRateLimitHold_AsksAgainWithTheNewSignIn()
    {
        const string otherAccess = "synthetic-other-account-access-token";
        var clock = new TestClock(Now);
        var source = new FakeCredentialSource(Blob(Now.AddHours(12)));
        var handler = new RecordingHandler(request =>
        {
            if (request.Headers.Authorization?.Parameter == otherAccess) return Default(request);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", "86400");
            return response;
        });
        var client = new AntigravityNativeClient(handler.Client(), new ListLogger<AntigravityNativeClient>(), source, clock: clock);
        (await client.FetchAsync()).Status.Should().Be(NativeUsageStatus.RateLimited);
        clock.Now = Now.AddMinutes(5);

        var sameSignIn = await client.FetchAsync();
        source.Json = Blob(Now.AddHours(12), otherAccess);
        var newSignIn = await client.FetchAsync();

        sameSignIn.Status.Should().Be(NativeUsageStatus.RateLimited);
        sameSignIn.NetworkCalls.Should().Be(0);
        newSignIn.Status.Should().Be(NativeUsageStatus.Ok);
        handler.Requests.Should().HaveCount(3, "one rate-limited call, none while held, two for the new sign-in");
    }

    [TestMethod]
    public async Task FetchAsync_WhenNetworkErrorAfterGoodReading_ServesLastGoodReadingAsCached()
    {
        var failing = false;
        var (client, _) = Create(Blob(Now.AddHours(12)), request => failing ? throw new HttpRequestException("synthetic network failure") : Default(request));
        await client.FetchAsync();

        failing = true;
        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Failed);
        result.Cached.Should().BeTrue();
        result.Primary.Should().NotBeNull();
    }

    [TestMethod]
    public async Task FetchAsync_WhenTimeoutAfterGoodReading_ServesLastGoodReadingAsCached()
    {
        var failing = false;
        var (client, _) = Create(Blob(Now.AddHours(12)), request => failing ? throw new TaskCanceledException("synthetic timeout") : Default(request));
        await client.FetchAsync();

        failing = true;
        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Failed);
        result.Message.Should().Contain("timed out");
        result.Cached.Should().BeTrue();
        result.Primary.Should().NotBeNull();
    }

    [TestMethod]
    public async Task FetchAsync_WhenUnauthorizedAfterGoodReading_DoesNotServeLastGoodReading()
    {
        var failing = false;
        var (client, _) = Create(Blob(Now.AddHours(12)), request => failing ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Default(request));
        await client.FetchAsync();

        failing = true;
        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Unauthorized);
        result.Cached.Should().BeFalse();
        result.HasUsage.Should().BeFalse();
    }

    // Review finding 6: the response body is read only up to a fixed cap.
    [TestMethod]
    public async Task FetchAsync_WhenResponseExceedsSizeLimit_FailsWithoutReadingWholeBody()
    {
        var body = new PaddedJsonStream("{\"currentTier\": {\"id\": \"free-tier\"}, \"cloudaicompanionProject\": \"synthetic-project-123\", \"padding\": \"",
            HugePadding, "\"}");
        var (client, _) = Create(Blob(Now.AddHours(12)), request =>
            request.RequestUri!.AbsolutePath == "/v1internal:loadCodeAssist" ? Streamed(body) : Default(request));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Failed);
        body.Served.Should().BeLessThanOrEqualTo(NativeHttp.MaxResponseBytes + 1);
    }

    // Review finding 20.1: an unreadable (corrupt) credential is a read failure, not a sign-out.
    [TestMethod]
    public async Task FetchAsync_WhenCredentialBlobIsMalformedJson_ReturnsFailedAndPreservesLastGood()
    {
        var source = new SwitchableCredentialSource { Json = Blob(Now.AddHours(12)) };
        var handler = new RecordingHandler(Default);
        var client = new AntigravityNativeClient(handler.Client(), new ListLogger<AntigravityNativeClient>(), source, null, new TestClock(Now));
        await client.FetchAsync();

        source.Json = "{broken";
        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Failed);
        result.Cached.Should().BeTrue();
        result.Primary.Should().NotBeNull();
    }

    // Review finding 20.6: one bucket id gives one extra window.
    [TestMethod]
    public void MapQuotaSummary_WhenDuplicateExtraBucketIdsReturned_DeduplicatesExtras()
    {
        var json = """
            {"groups": [
              {"displayName": "Claude and GPT models", "buckets": [
                {"bucketId": "3p-5h", "window": "5h", "remainingFraction": 0.9, "resetTime": "2026-11-25T09:00:00Z"},
                {"bucketId": "3p-5h", "window": "5h", "remainingFraction": 0.5, "resetTime": "2026-11-25T09:00:00Z"}
              ]},
              {"displayName": "Gemini models", "buckets": [
                {"bucketId": "gemini-5h", "window": "5h", "remainingFraction": 0.2, "resetTime": "2026-11-25T09:38:00Z"},
                {"bucketId": "gemini-weekly", "window": "weekly", "remainingFraction": 0.7}
              ]}
            ]}
            """;
        var summary = System.Text.Json.JsonSerializer.Deserialize(json, NativeJsonContext.Default.QuotaSummaryResponse)!;

        var result = AntigravityNativeClient.MapQuotaSummary(summary, null, Now)!;

        result.ExtraWindows.Select(e => e.Id).Should().Equal("antigravity-quota-summary-3p-5h");
    }

    private sealed class SwitchableCredentialSource : IAntigravityCredentialSource
    {
        public string? Json { get; set; }
        public SensitiveBuffer? ReadBlob() => Json == null ? null : SensitiveBuffer.From(System.Text.Encoding.UTF8.GetBytes(Json));
    }

    [TestMethod]
    public async Task FetchAsync_WhenFailureBeforeAnyGoodReading_ReturnsFailureWithoutCachedRow()
    {
        var (client, _) = Create(Blob(Now.AddHours(12)), _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Failed);
        result.Cached.Should().BeFalse();
        result.HasUsage.Should().BeFalse();
    }

    [TestMethod]
    public async Task FetchAsync_WhenServedLastGoodHasPastReset_ReportsThatWindowAsUnused()
    {
        var failing = false;
        var clock = new TestClock(Now);
        var (client, _) = Create(Blob(Now.AddHours(12)), request => failing ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Default(request), clock: clock);
        await client.FetchAsync();

        // 10:00: the Gemini 5-hour window (09:38) and the Claude/GPT 5-hour window (09:00) have reset; the weekly ones have not.
        failing = true;
        clock.Now = Now.AddHours(4);
        var result = await client.FetchAsync();

        result.Cached.Should().BeTrue();
        result.Primary!.UsedPercent.Should().Be(0);
        result.Primary.ResetsAt.Should().BeNull();
        result.Secondary!.UsedPercent.Should().BeApproximately(39, 1e-9);
        result.Secondary.ResetsAt.Should().NotBeNull();
        result.ExtraWindows[0].Window.UsedPercent.Should().Be(0);
        result.ExtraWindows[0].Window.ResetsAt.Should().BeNull();
        result.ExtraWindows[1].Window.UsedPercent.Should().BeApproximately(25, 1e-9);
        result.ExtraWindows[1].Window.ResetsAt.Should().NotBeNull();
    }

    [TestMethod]
    public async Task FetchAsync_WhenNoProject_DoesNotOnboard()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)), request => request.RequestUri!.AbsolutePath switch
        {
            "/v1internal:loadCodeAssist" => Json("""{"currentTier": {"id": "free-tier"}, "allowedTiers": [{"id": "free-tier", "isDefault": true}]}"""),
            "/v1internal:retrieveUserQuotaSummary" => Json(SummaryJson),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        handler.Requests.Should().NotContain(r => r.RequestUri!.AbsolutePath.Contains("onboardUser"));
        handler.Bodies[1].Should().Be("{}");
    }

    [TestMethod]
    public async Task FetchAsync_WhenClientRejectedForConsumerTier_ReturnsUnauthorized()
    {
        var (client, _) = Create(Blob(Now.AddMinutes(30)), _ =>
            Json("""{"ineligibleTiers": [{"reasonCode": "GOOGLE_TOS_NOT_SUPPORTED_BY_CLIENT"}]}"""));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Unauthorized);
        result.NetworkCalls.Should().Be(1);
    }

    /// <summary>Real <c>agy usage --json</c> output shape (numbers rounded).</summary>
    private const string AgyUsageJson = """
        {"status": "SUCCESS", "command": {"name": "usage", "data": {"groups": [
          {"name": "Gemini Models", "buckets": [
            {"id": "gemini-weekly", "name": "Weekly Limit Remaining", "window": "weekly", "remaining_fraction": 0.75, "reset_time": "2026-11-30T14:49:40Z"},
            {"id": "gemini-5h", "name": "Five Hour Limit Remaining", "window": "5h", "remaining_fraction": 0.25, "reset_time": "2026-11-24T19:49:40Z"}]},
          {"name": "Claude and GPT models", "buckets": [
            {"id": "3p-weekly", "name": "Weekly Limit Remaining", "window": "weekly", "remaining_fraction": 0.6, "reset_time": "2026-11-30T14:49:48Z"},
            {"id": "3p-5h", "name": "Five Hour Limit Remaining", "window": "5h", "remaining_fraction": 0.9, "reset_time": "2026-11-24T19:49:48Z"}]}
        ]}}}
        """;

    private sealed class FakeUsageReader(QuotaSummaryResponse? summary) : IAgyUsageReader
    {
        public int Reads { get; private set; }
        public Task<QuotaSummaryResponse?> ReadAsync(CancellationToken ct) { Reads++; return Task.FromResult(summary); }
    }

    [TestMethod]
    public void Parse_WhenAgyUsageJson_MapsGeminiWindowsAndClaudeExtras()
    {
        var summary = AgyUsageParser.Parse(AgyUsageJson);

        var result = AntigravityNativeClient.MapQuotaSummary(summary!, null, Now);

        result!.Primary!.UsedPercent.Should().BeApproximately(75, 0.01);
        result.Primary.WindowMinutes.Should().Be(300);
        result.Secondary!.UsedPercent.Should().BeApproximately(25, 0.01);
        result.Secondary.WindowMinutes.Should().Be(10080);
        result.ExtraWindows.Select(e => e.Id).Should().BeEquivalentTo(
            AntigravityNativeClient.WindowIdPrefix + "3p-5h", AntigravityNativeClient.WindowIdPrefix + "3p-weekly");
    }

    [TestMethod]
    public void Parse_WhenNotUsageOutput_ReturnsNull()
    {
        AgyUsageParser.Parse("not json").Should().BeNull();
        AgyUsageParser.Parse("""{"command": {"name": "models", "data": {}}}""").Should().BeNull();
        AgyUsageParser.Parse("""{"command": {"data": {"groups": []}}}""").Should().BeNull();
    }

    [TestMethod]
    public async Task FetchAsync_WhenNoProjectAndUsageReader_UsesAgyUsage()
    {
        var reader = new FakeUsageReader(AgyUsageParser.Parse(AgyUsageJson));
        var handler = new RecordingHandler(_ =>
            Json("""{"ineligibleTiers": [{"reasonCode": "GOOGLE_TOS_NOT_SUPPORTED_BY_CLIENT"}]}"""));
        var client = new AntigravityNativeClient(handler.Client(), new ListLogger<AntigravityNativeClient>(),
            new FakeCredentialSource(Blob(Now.AddMinutes(30))), clock: new TestClock(Now), accountKey: "gemini:work", usageReader: reader);

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        result.Primary!.UsedPercent.Should().BeApproximately(75, 0.01);
        reader.Reads.Should().Be(1);
        result.NetworkCalls.Should().Be(1);
    }

    [TestMethod]
    public async Task FetchAsync_WhenUsageReaderFails_StillReportsRejectedClient()
    {
        var handler = new RecordingHandler(_ =>
            Json("""{"ineligibleTiers": [{"reasonCode": "GOOGLE_TOS_NOT_SUPPORTED_BY_CLIENT"}]}"""));
        var client = new AntigravityNativeClient(handler.Client(), new ListLogger<AntigravityNativeClient>(),
            new FakeCredentialSource(Blob(Now.AddMinutes(30))), clock: new TestClock(Now), usageReader: new FakeUsageReader(null));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Unauthorized);
    }

    [TestMethod]
    public async Task FetchAsync_WhenSummaryFails_FallsBackToAvailableModels()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)), request => request.RequestUri!.AbsolutePath switch
        {
            "/v1internal:loadCodeAssist" => Json(LoadCodeAssistJson),
            "/v1internal:retrieveUserQuotaSummary" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "/v1internal:fetchAvailableModels" => Json("""
                {"models": {
                  "gemini-3-pro-high": {"displayName": "Gemini 3 Pro", "quotaInfo": {"remainingFraction": 0.4, "resetTime": "2026-11-25T09:00:00Z"}},
                  "gemini-3-flash-lite": {"quotaInfo": {"remainingFraction": 0.1}},
                  "claude-sonnet-4-6": {"quotaInfo": {"remainingFraction": 0.8, "resetTime": "2026-11-25T10:00:00Z"}}
                }}
                """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        result.NetworkCalls.Should().Be(3);
        result.Primary!.UsedPercent.Should().BeApproximately(60, 1e-9);
        result.Primary.WindowMinutes.Should().Be(300);
        result.Secondary.Should().BeNull("Claude/GPT models never stand in for Gemini's weekly window");
        handler.Requests.Should().HaveCount(3);
        handler.Requests[2].RequestUri!.Host.Should().Be("daily-cloudcode-pa.googleapis.com");
    }

    [TestMethod]
    [DataRow("{}", NativeUsageStatus.Failed)]
    [DataRow(LoadCodeAssistJson, NativeUsageStatus.Ok)]
    [DataRow("""{"currentTier":{"id":"free-tier"}}""", NativeUsageStatus.Ok)]
    public async Task FetchAsync_WhenModelsShowFullQuota_RequiresOnboardingEvidence(string codeAssist, NativeUsageStatus expected)
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)), request => request.RequestUri!.AbsolutePath switch
        {
            "/v1internal:loadCodeAssist" => Json(codeAssist),
            "/v1internal:fetchAvailableModels" => Json("""
                {"models":{"gemini-pro":{"quotaInfo":{"remainingFraction":1}}}}
                """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await client.FetchAsync();

        handler.Requests.Should().HaveCount(3);
        result.Status.Should().Be(expected);
        if (expected == NativeUsageStatus.Ok) result.Primary!.UsedPercent.Should().Be(0);
    }

    [TestMethod]
    public async Task FetchAsync_WhenLoadCodeAssistUnauthorized_ReturnsUnauthorized()
    {
        var (client, _) = Create(Blob(Now.AddMinutes(30)), _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Unauthorized);
        result.HttpStatus.Should().Be(401);
    }

    [TestMethod]
    public void MapQuotaSummary_WhenGeminiWindowsMissing_UsesGeminiRepresentativesOnly()
    {
        var summary = System.Text.Json.JsonSerializer.Deserialize("""
            {"response": {"groups": [
              {"displayName": "Claude and GPT models", "buckets": [{"bucketId": "3p-5h", "window": "5h", "remainingFraction": 0.5}]},
              {"displayName": "Gemini 4 Argon", "buckets": [{"bucketId": "argon-daily", "displayName": "Daily", "remainingFraction": 0.9},
                                                           {"bucketId": "argon-off", "displayName": "Off", "disabled": true, "remainingFraction": 0.1}]}
            ]}}
            """, NativeJsonContext.Default.QuotaSummaryResponse)!;

        var result = AntigravityNativeClient.MapQuotaSummary(summary, "Paid", Now)!;

        result.Primary!.UsedPercent.Should().BeApproximately(10, 1e-9, "the versioned Gemini group is Gemini family by title");
        result.Primary.WindowMinutes.Should().Be(0);
        result.Secondary.Should().BeNull("the Claude/GPT group never fills Gemini's weekly window");
        result.ExtraWindows.Select(e => e.Title).Should().Equal("Claude and GPT 5-hour", "Gemini 4 Argon Daily");
        result.LoginMethod.Should().Be("Paid");
    }

    [TestMethod]
    public void MapQuotaSummary_WhenGeminiWeeklyIsAbsent_KeepsEveryThirdPartyBucketAsExtra()
    {
        var summary = System.Text.Json.JsonSerializer.Deserialize("""
            {"groups":[
              {"displayName":"Gemini models","buckets":[{"bucketId":"gemini-5h","remainingFraction":0.8}]},
              {"displayName":"Claude and GPT models","buckets":[
                {"bucketId":"3p-daily","remainingFraction":0.1},
                {"bucketId":"3p-weekly","remainingFraction":0.7},
                {"bucketId":"3p-5h","remainingFraction":0.9}
              ]}
            ]}
            """, NativeJsonContext.Default.QuotaSummaryResponse)!;

        var result = AntigravityNativeClient.MapQuotaSummary(summary, null, Now)!;

        result.Primary!.UsedPercent.Should().BeApproximately(20, 1e-9);
        result.Secondary.Should().BeNull();
        result.ExtraWindows.Select(e => e.Id).Should().BeEquivalentTo(
            "antigravity-quota-summary-3p-daily", "antigravity-quota-summary-3p-weekly", "antigravity-quota-summary-3p-5h");
    }

    [TestMethod]
    public void MapQuotaSummary_WhenCodeIsError_IsIgnoredByClient()
    {
        var summary = System.Text.Json.JsonSerializer.Deserialize("""{"code": 7, "groups": []}""", NativeJsonContext.Default.QuotaSummaryResponse)!;

        summary.CodeIsError.Should().BeTrue();
        AntigravityNativeClient.MapQuotaSummary(summary, null, Now).Should().BeNull();
    }

    // Live shapes from December 2026: the old User-Agent got only the Claude/GPT group, a current hub version gets both.
    private const string ClaudeOnlySummaryJson = """
        {"groups":[{"displayName":"Claude and GPT models","description":"Models within this group: Claude Opus 5.5, Claude Sonnet 5.5","buckets":[
          {"bucketId":"3p-weekly","displayName":"Weekly Limit Remaining","window":"weekly","resetTime":"2026-12-03T00:50:15Z","remainingFraction":0},
          {"bucketId":"3p-5h","displayName":"Five Hour Limit Remaining","window":"5h","disabled":true,"remainingFraction":1}]}]}
        """;

    private const string BothGroupsSummaryJson = """
        {"groups":[
          {"displayName":"Gemini Models","buckets":[
            {"bucketId":"gemini-weekly","window":"weekly","remainingFraction":0.17384867,"resetTime":"2026-12-03T08:23:12Z"},
            {"bucketId":"gemini-5h","window":"5h","remainingFraction":0.9888631,"resetTime":"2026-12-01T06:08:52Z"}]},
          {"displayName":"Claude and GPT models","buckets":[
            {"bucketId":"3p-weekly","displayName":"Weekly Limit Remaining","window":"weekly","resetTime":"2026-12-03T00:50:15Z","remainingFraction":0},
            {"bucketId":"3p-5h","displayName":"Five Hour Limit Remaining","window":"5h","disabled":true,"remainingFraction":1}]}
        ]}
        """;

    [TestMethod]
    public void MapQuotaSummary_WhenOnlyClaudeGroupReturned_IsUnusable()
    {
        var summary = System.Text.Json.JsonSerializer.Deserialize(ClaudeOnlySummaryJson, NativeJsonContext.Default.QuotaSummaryResponse)!;

        AntigravityNativeClient.MapQuotaSummary(summary, null, Now).Should().BeNull("a Claude/GPT weekly must never be shown as Gemini's");
    }

    [TestMethod]
    public void MapQuotaSummary_WhenBothGroupsReturned_MapsGeminiAndKeepsClaudeAsExtra()
    {
        var summary = System.Text.Json.JsonSerializer.Deserialize(BothGroupsSummaryJson, NativeJsonContext.Default.QuotaSummaryResponse)!;

        var result = AntigravityNativeClient.MapQuotaSummary(summary, null, Now)!;

        result.Primary!.UsedPercent.Should().BeApproximately(1.1, 0.05);
        result.Primary.WindowMinutes.Should().Be(300);
        result.Secondary!.UsedPercent.Should().BeApproximately(82.6, 0.05);
        result.Secondary.WindowMinutes.Should().Be(10080);
        result.Secondary.ResetsAt.Should().Be(new DateTimeOffset(2026, 12, 3, 8, 23, 12, TimeSpan.Zero));
        result.ExtraWindows.Select(e => (e.Id, e.Title)).Should().Equal(
            ("antigravity-quota-summary-3p-weekly", "Claude and GPT weekly"));
        result.ExtraWindows[0].Window.UsedPercent.Should().Be(100);
    }

    [TestMethod]
    public async Task FetchAsync_WhenSummaryHasOnlyClaudeGroup_FallsBackToAvailableModels()
    {
        var (client, handler) = Create(Blob(Now.AddMinutes(30)), request => request.RequestUri!.AbsolutePath switch
        {
            "/v1internal:loadCodeAssist" => Json(LoadCodeAssistJson),
            "/v1internal:retrieveUserQuotaSummary" => Json(ClaudeOnlySummaryJson),
            "/v1internal:fetchAvailableModels" => Json("""
                {"models": {
                  "gemini-3-pro-high": {"quotaInfo": {"remainingFraction": 0.1738, "resetTime": "2026-12-03T08:23:12Z"}},
                  "claude-sonnet-5-5": {"quotaInfo": {"remainingFraction": 1, "resetTime": "2026-12-03T00:50:15Z"}}
                }}
                """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await client.FetchAsync();

        result.Status.Should().Be(NativeUsageStatus.Ok);
        result.NetworkCalls.Should().Be(3);
        handler.Requests.Should().HaveCount(3);
        result.Primary.Should().BeNull();
        result.Secondary!.UsedPercent.Should().BeApproximately(82.6, 0.05);
        result.ExtraWindows.Should().BeEmpty();
    }

    [TestMethod]
    public void MapAvailableModels_WhenGeminiResetsMoreThanFiveHoursAway_UsesWeeklyAndIgnoresClaude()
    {
        var models = System.Text.Json.JsonSerializer.Deserialize("""
            {"models": {
              "gemini-3-pro-high": {"quotaInfo": {"remainingFraction": 0.1738, "resetTime": "2026-12-03T08:23:12Z"}},
              "gemini-3-flash": {"quotaInfo": {"remainingFraction": 0.5, "resetTime": "2026-12-03T08:23:12Z"}},
              "claude-sonnet-5-5": {"quotaInfo": {"remainingFraction": 1}}
            }}
            """, NativeJsonContext.Default.AvailableModelsResponse)!;

        var result = AntigravityNativeClient.MapAvailableModels(models, null, Now, onboarded: true)!;

        result.Primary.Should().BeNull();
        result.Secondary!.UsedPercent.Should().BeApproximately(82.6, 0.05);
        result.Secondary.WindowMinutes.Should().Be(10080);
    }

    [TestMethod]
    public void MapAvailableModels_WhenOnlyClaudeModelsReturned_IsUnusable()
    {
        var models = System.Text.Json.JsonSerializer.Deserialize("""
            {"models": {"claude-sonnet-5-5": {"quotaInfo": {"remainingFraction": 0.2}}}}
            """, NativeJsonContext.Default.AvailableModelsResponse)!;

        AntigravityNativeClient.MapAvailableModels(models, null, Now, onboarded: true).Should().BeNull();
    }

    [TestMethod]
    [DataRow(null, "antigravity/hub/2.36.0 linux/amd64")]
    [DataRow("2.9.1", "antigravity/hub/2.36.0 linux/amd64")]
    [DataRow("2.35.9", "antigravity/hub/2.36.0 linux/amd64")]
    [DataRow("2.36.0", "antigravity/hub/2.36.0 linux/amd64")]
    [DataRow("2.40.3", "antigravity/hub/2.40.3 linux/amd64")]
    [DataRow("3.1.0", "antigravity/hub/3.1.0 linux/amd64")]
    public void BuildUserAgent_WhenInstalledVersionGiven_UsesItOnlyAtOrAboveTheFloor(string? installed, string expected) =>
        AntigravityNativeClient.BuildUserAgent(installed == null ? null : Version.Parse(installed)).Should().Be(expected);

    [TestMethod]
    public void BuildUserAgent_WhenInstalledVersionHasFourParts_DropsTheRevision() =>
        AntigravityNativeClient.BuildUserAgent(new Version(2, 40, 3, 7)).Should().Be("antigravity/hub/2.40.3 linux/amd64");

    [TestMethod]
    [DataRow("""{"paidTier": {"id": "g1-pro-tier", "name": "Google AI Pro"}}""", "someone@gmail.com", "Google AI Pro")]
    [DataRow("""{"paidTier": {"id": "g1-pro-tier"}}""", "someone@gmail.com", "Paid")]
    [DataRow("""{"currentTier": {"id": "standard-tier"}}""", "someone@gmail.com", "Paid")]
    [DataRow("""{"currentTier": {"id": "free-tier"}}""", "someone@gmail.com", "Free")]
    [DataRow("""{"currentTier": {"id": "free-tier"}}""", "someone@example.org", "Workspace")]
    [DataRow("""{"currentTier": {"id": "legacy-tier"}}""", null, "Legacy")]
    public void ResolvePlan_WhenTierGiven_MatchesUpstream(string json, string? email, string expected)
    {
        var response = System.Text.Json.JsonSerializer.Deserialize(json, NativeJsonContext.Default.CodeAssistResponse)!;

        AntigravityNativeClient.ResolvePlan(response, email).Should().Be(expected);
    }
}
