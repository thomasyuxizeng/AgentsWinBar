using System.Net;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Services;

[TestClass]
public class DeepSeekAllowanceClientTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-29T00:00:00Z");
    private const string Harbor = """
        {"used_pct":100,"exhausted":true,"period_started_at":"2026-12-23T00:00:00Z","reset_at":"2026-12-30T00:00:00Z"}
        """;
    private const string Vercel = """
        {"balance":"900","token_pass":{"remaining":"12.34","resets_at":"2027-01-28T00:00:00Z",
         "window":{"limit":"4.00","used":"1.25","started_at":"2026-12-28T23:00:00Z","resets_at":"2026-12-29T04:00:00Z"}}}
        """;

    private sealed class Handler(string harbor, string vercel) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            request.Method.Should().Be(HttpMethod.Get);
            var isHarbor = request.RequestUri!.AbsoluteUri == "https://tokenharbor.ai/api/cli/free-tier";
            if (!isHarbor) request.RequestUri.AbsoluteUri.Should().Be("https://ai-gateway.vercel.sh/v1/credits");
            request.Headers.Authorization!.ToString().Should().Be(isHarbor ? "Bearer TokenHarbor" : "Bearer Vercel");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(isHarbor ? harbor : vercel) });
        }
    }

    private static DeepSeekMeter Meter(DeepSeekReading reading) =>
        DeepSeekUsageCalculator.Build(reading.Route, Now, [], DeepSeekSourceState.Unavailable, false,
            new(Now.AddMinutes(-1), Now.AddHours(2), true), reading);

    [TestMethod]
    public async Task ReadAsync_ProviderValues_OverrideLocalBlocksAndPopulateReadingsWithoutLogs()
    {
        var handler = new Handler(Harbor, Vercel);
        using var http = new HttpClient(handler);
        var api = new DeepSeekAllowanceClient(http, route => route.ToString());
        var readings = await api.ReadAsync(Now, default);
        var meters = readings.Select(Meter).ToArray();
        meters[0].BlockedUntilUtc.Should().Be(Now.AddDays(1));
        meters[1].BlockedUntilUtc.Should().BeNull();
        meters[1].Windows[1].Reported!.RemainingUsd.Should().Be(12.34m);
        var data = DeepSeekReadings.For(new(Now, meters), [DeepSeekRoute.TokenHarbor, DeepSeekRoute.Vercel], Now);
        data[0].Weekly!.Percent.Should().Be(100);
        data[0].Weekly!.NoMeter.Should().BeFalse();
        data[1].Session!.Percent.Should().Be(31.25);
        data[1].ExtraWindows.Single().Window.Percent.Should().Be(38.3);
        data.Should().OnlyContain(d => !d.IsEstimate && d.Status == "remote");
        await api.ReadAsync(Now.AddSeconds(59), default);
        handler.Calls.Should().Be(2);
        await api.ReadAsync(Now.AddMinutes(1), default);
        handler.Calls.Should().Be(4);
    }

    [TestMethod]
    public async Task ReadAsync_MissingKeyAndMalformedResponse_RetainsLocalFallback()
    {
        using var http = new HttpClient(new Handler(Harbor, "{}"));
        var api = new DeepSeekAllowanceClient(http, route => route == DeepSeekRoute.Vercel ? route.ToString() : null);
        var readings = await api.ReadAsync(Now, default);
        readings[0].State.Should().Be(DeepSeekApiState.MissingKey);
        readings[1].State.Should().Be(DeepSeekApiState.Unavailable);
        var meter = DeepSeekUsageCalculator.Build(DeepSeekRoute.Vercel, Now, [], DeepSeekSourceState.Available,
            false, null, readings[1]);
        meter.Windows[1].Estimate.Should().NotBeNull();
    }

    [TestMethod]
    public async Task ReadAsync_NoPassAndDisabledFreeTier_DoesNotPromiseReset()
    {
        using var http = new HttpClient(new Handler("""{"free_unavailable":true,"exhausted":true,"used_pct":100}""",
            """{"token_pass":null}"""));
        var api = new DeepSeekAllowanceClient(http, route => route.ToString());
        var readings = await api.ReadAsync(Now, default);
        readings[0].State.Should().Be(DeepSeekApiState.FreeUnavailable);
        Meter(readings[0]).Windows.Single().ResetUtc.Should().BeNull();
        readings[1].State.Should().Be(DeepSeekApiState.NoPass);
        Meter(readings[1]).Windows.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ReadAsync_WhenTheGrantIsReported_MeasuresTheMonthAgainstIt()
    {
        using var http = new HttpClient(new Handler("invalid", Vercel.Replace("\"remaining\"", "\"granted\":\"50\",\"remaining\"")));
        var month = (await new DeepSeekAllowanceClient(http, route => route.ToString()).ReadAsync(Now, default))[1].Windows[1].Reported!;
        (month.LimitUsd, month.UsedUsd, month.Percent).Should().Be((50m, 37.66m, 75.32m));
    }

    [TestMethod]
    public async Task ReadAsync_UnknownBalance_KeepsLiveShortWindowWithoutInventingMonthlyUse()
    {
        using var http = new HttpClient(new Handler("invalid", Vercel.Replace("\"12.34\"", "null")));
        var readings = await new DeepSeekAllowanceClient(http, route => route.ToString()).ReadAsync(Now, default);
        readings[0].State.Should().Be(DeepSeekApiState.Unavailable);
        readings[1].Windows[0].Reported!.Percent.Should().Be(31.25m);
        readings[1].Windows[1].Reported!.Percent.Should().BeNull();
    }
}
