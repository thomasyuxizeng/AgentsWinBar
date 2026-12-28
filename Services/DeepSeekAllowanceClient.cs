using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AgentsWinBar.Models;
using AgentsWinBar.Services.Native;

namespace AgentsWinBar.Services;

internal sealed record DeepSeekReading(DeepSeekRoute Route, DeepSeekApiState State,
    DateTimeOffset ReadUtc, params DeepSeekWindow[] Windows);

internal sealed class DeepSeekAllowanceClient
{
    private static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 64 * 1024 };

    private readonly HttpClient _http;
    private readonly Func<DeepSeekRoute, string?> _key;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<DeepSeekRoute, DeepSeekReading> _cache = [];

    internal DeepSeekAllowanceClient(HttpClient? http = null, Func<DeepSeekRoute, string?>? key = null)
    {
        _http = http ?? Shared;
        _key = key ?? ReadKey;
    }

    private static string? ReadKey(DeepSeekRoute route)
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name)
            ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        if (route == DeepSeekRoute.TokenHarbor)
            return Env("TOKENHARBOR_API_KEY") ?? Env("TOKEN_HARBOR_API_KEY");

        using var blob = new WindowsCredentialManagerSource("AgentsWinBar:VercelTokenPass").ReadBlob();
        return blob == null ? Env("AI_GATEWAY_API_KEY") : Encoding.Unicode.GetString(blob.Array, 0, blob.Length);
    }

    internal async Task<DeepSeekReading[]> ReadAsync(DateTimeOffset now, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = await Task.WhenAll(
                FetchAsync(DeepSeekRoute.TokenHarbor, "https://tokenharbor.ai/api/cli/free-tier", now, ct),
                FetchAsync(DeepSeekRoute.Vercel, "https://ai-gateway.vercel.sh/v1/credits", now, ct)).ConfigureAwait(false);
            foreach (var result in results) _cache[result.Route] = result;
            return results;
        }
        finally { _gate.Release(); }
    }

    private async Task<DeepSeekReading> FetchAsync(DeepSeekRoute route, string url, DateTimeOffset now, CancellationToken ct)
    {
        if (_cache.TryGetValue(route, out var prior) && now >= prior.ReadUtc && now < prior.ReadUtc.AddMinutes(1)
            && !prior.Windows.Any(w => w.ResetUtc <= now)) return prior;
        try
        {
            var key = _key(route)?.Trim();
            if (string.IsNullOrEmpty(key)) return new(route, DeepSeekApiState.MissingKey, now);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(route, DeepSeekApiState.Rejected, now);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            var reading = route == DeepSeekRoute.TokenHarbor ? Harbor(doc.RootElement, now) : Vercel(doc.RootElement, now);
            if (reading.Windows.Any(w => w.ResetUtc <= now)) throw new JsonException();
            return reading;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or ArgumentException or InvalidOperationException or JsonException or FormatException or KeyNotFoundException or OverflowException)
        {
            // Never expose response bodies, authentication headers or transport details.
            return new(route, DeepSeekApiState.Unavailable, now);
        }
    }

    private static DateTimeOffset? Time(JsonElement data, string name)
    {
        var value = data.GetProperty(name);
        return value.ValueKind == JsonValueKind.Null ? null : value.GetDateTimeOffset().ToUniversalTime();
    }

    private static decimal Amount(JsonElement value)
    {
        var number = value.ValueKind == JsonValueKind.String
            ? decimal.Parse(value.GetString()!, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
            : value.GetDecimal();
        return number >= 0 ? number : throw new JsonException();
    }

    private static DeepSeekReading Harbor(JsonElement root, DateTimeOffset now)
    {
        var unavailable = root.TryGetProperty("free_unavailable", out var flag) && flag.GetBoolean();
        var pct = Amount(root.GetProperty("used_pct"));
        if (pct > 100) throw new JsonException();
        var start = unavailable ? null : Time(root, "period_started_at");
        var reset = unavailable ? null : Time(root, "reset_at");
        if (start.HasValue != reset.HasValue || start >= reset) throw new JsonException();
        return new(DeepSeekRoute.TokenHarbor, unavailable ? DeepSeekApiState.FreeUnavailable : DeepSeekApiState.Live, now,
            new DeepSeekWindow(DeepSeekWindowKind.SevenDays, start, reset, false, null, null,
                new(pct, Exhausted: root.GetProperty("exhausted").GetBoolean())));
    }

    private static DeepSeekReading Vercel(JsonElement root, DateTimeOffset now)
    {
        var pass = root.GetProperty("token_pass");
        if (pass.ValueKind == JsonValueKind.Null) return new(DeepSeekRoute.Vercel, DeepSeekApiState.NoPass, now);
        var reset = Time(pass, "resets_at") ?? throw new JsonException();
        var balance = pass.GetProperty("remaining");
        decimal? remaining = balance.ValueKind == JsonValueKind.Null ? null : Amount(balance);
        var windows = new List<DeepSeekWindow>();
        decimal? monthly = pass.TryGetProperty("granted", out var grant) && grant.ValueKind != JsonValueKind.Null ? Amount(grant) : null;
        if (monthly == 0) monthly = null;
        var window = pass.GetProperty("window");
        if (window.ValueKind != JsonValueKind.Null)
        {
            var limit = Amount(window.GetProperty("limit"));
            var used = Amount(window.GetProperty("used"));
            var start = Time(window, "started_at");
            var end = Time(window, "resets_at");
            if (limit == 0 || start.HasValue != end.HasValue || start >= end || (start == null && used > 0))
                throw new JsonException();
            windows.Add(new(DeepSeekWindowKind.FiveHours, start, end, false, null, null,
                new(used * 100 / limit, used, limit, Math.Max(0, limit - used), used >= limit)));
            // Without the grant: the standard pass's five-hour limit is 20% of it, in pass credit units.
            monthly ??= limit * 5;
        }
        var spent = remaining <= monthly ? monthly - remaining : null;
        windows.Add(new(DeepSeekWindowKind.BillingMonth, reset.AddMonths(-1), reset, false, null, null,
            new(spent * 100 / monthly, spent, monthly, remaining, remaining.HasValue ? remaining == 0 : null)));
        return new(DeepSeekRoute.Vercel, DeepSeekApiState.Live, now, windows.ToArray());
    }
}
