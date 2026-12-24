using System.Net;
using System.Text.Json;
using AgentsWinBar.Models;
using Microsoft.Extensions.Logging;

namespace AgentsWinBar.Services.Native;

/// <summary>The fields of the Codex CLI's auth.json this reader uses. The access token never leaves this process.</summary>
public sealed record CodexCredentials(string AccessToken, string? AccountId, DateTimeOffset? ExpiresAt, DateTimeOffset? LastRefresh)
{
    /// <summary>The generated ToString would print <see cref="AccessToken"/>; this one prints no token or account value.</summary>
    public override string ToString() => $"CodexCredentials {{ ExpiresAt = {ExpiresAt:o}, LastRefresh = {LastRefresh:o} }}";
}

/// <summary>What auth.json holds: a ChatGPT sign-in, only an API key, or nothing usable.</summary>
public enum CodexCredentialKind { Missing, ApiKeyOnly, ChatGpt }

public sealed record CodexNativeOptions
{
    /// <summary>
    /// Defaults to %USERPROFILE%\.codex\auth.json: the default profile only, CODEX_HOME is not honored.
    /// A path set here always wins.
    /// </summary>
    public string? AuthPath { get; init; }
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Upstream identifies itself as "CodexBar"; kept for parity with the working WSL route.</summary>
    public string UserAgent { get; init; } = "CodexBar";
    /// <summary>The usage endpoint (a Debug build's test hooks point it at the fake provider server).</summary>
    public Uri UsageUri { get; init; } = CodexNativeClient.UsageUri;
    /// <summary>The list of banked resets, read beside the usage.</summary>
    public Uri ResetCreditsUri { get; init; } = CodexNativeClient.ResetCreditsUri;
    /// <summary>The list is an extra: it may hold a refresh up only this long.</summary>
    public TimeSpan ResetCreditsTimeout { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Banked resets rarely change: their list is read again only after this long, or when their number changes.</summary>
    public TimeSpan ResetCreditsInterval { get; init; } = TimeSpan.FromMinutes(30);

    public string ResolveAuthPath()
    {
        if (!string.IsNullOrWhiteSpace(AuthPath)) return AuthPath;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json");
    }
}

/// <summary>
/// Reads Codex plan usage from ChatGPT's wham/usage endpoint with the Windows Codex CLI sign-in, read-only.
/// Port of upstream CodexBar's CodexOAuthUsageFetcher (usage call only) and its window normalizer, plus the list of banked resets.
/// Never refreshes or writes the token: an expired token yields <see cref="NativeUsageStatus.SignInExpired"/>. An
/// expired sign-in and transient failures (network, timeout, 5xx, 429) serve the last good reading as cached.
/// </summary>
public sealed class CodexNativeClient : INativeUsageClient, IRateLimitedUsageClient, INativeUsageFailureSource
{
    public static readonly Uri UsageUri = new("https://chatgpt.com/backend-api/wham/usage");
    public static readonly Uri ResetCreditsUri = new("https://chatgpt.com/backend-api/wham/rate-limit-reset-credits");
    private const int SessionMinutes = 5 * 60;
    private const int WeeklyMinutes = 7 * 24 * 60;
    private const int FreePlanMinutes = 30 * 24 * 60;

    private readonly HttpClient _http;
    private readonly ILogger<CodexNativeClient> _logger;
    private readonly CodexNativeOptions _options;
    private readonly TimeProvider _clock;
    private readonly NativeLastGoodStore _lastGood = new();
    private readonly NativeRateLimitHold _rateLimit = new();
    private readonly NativeUsageFailureLog _failureLog;
    private ResetCreditsRead? _resetCredits;

    /// <summary>The last read of the banked resets: whose they are (a hash of the sign-in), how many the usage answer gave then, and the list, null when it could not be read.</summary>
    private sealed record ResetCreditsRead(byte[] SignIn, int? Count, DateTimeOffset At, IReadOnlyList<BankedReset>? Rows);

    public CodexNativeClient(HttpClient http, ILogger<CodexNativeClient> logger, CodexNativeOptions? options = null, TimeProvider? clock = null)
    {
        _http = http;
        _logger = logger;
        _options = options ?? new CodexNativeOptions();
        _clock = clock ?? TimeProvider.System;
        ProviderId = ProviderConstants.ValidateAndNormalize("codex");
        _failureLog = new(ProviderId, _clock);
    }

    public string ProviderId { get; }
    NativeUsageFailureLog INativeUsageFailureSource.FailureLog => _failureLog;

    public DateTimeOffset? RateLimitedUntil => _rateLimit.Until(_clock.GetUtcNow());

    public async Task<NativeUsageResult> FetchAsync(CancellationToken ct = default)
    {
        var result = await FetchCoreAsync(ct).ConfigureAwait(false);
        _failureLog.Observe(result, _logger);
        return _lastGood.Apply(result, _clock.GetUtcNow());
    }

    private async Task<NativeUsageResult> FetchCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();
        (CodexCredentialKind Kind, CodexCredentials? Credentials) read;
        try
        {
            read = await ReadCredentialsAsync(_options.ResolveAuthPath(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _logger.LogWarning("Codex auth.json could not be read ({Type})", ex.GetType().Name);
            return Fail(NativeUsageStatus.Failed, null, "The Codex sign-in file could not be read.");
        }
        if (read.Credentials is not { } credentials)
            return Fail(NativeUsageStatus.SignInMissing, null, read.Kind == CodexCredentialKind.ApiKeyOnly
                ? "Codex on Windows is signed in with an API key; plan limits need a ChatGPT sign-in (codex login)."
                : "Not signed in to Codex on Windows. Run codex login on Windows.");
        // A rate limit holds only for the sign-in it was answered to; a new sign-in is asked again.
        if (_rateLimit.Get(now, credentials.AccessToken) is { } held) return held;
        if (credentials.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            var ago = now - expiresAt;
            return Fail(NativeUsageStatus.SignInExpired, null,
                $"Codex sign-in expired {NativeParse.Ago(ago)} ago. Run Codex on Windows to renew it.") with { ExpiredFor = ago };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _options.UsageUri);
            NativeHttp.SetBearer(request, credentials.AccessToken);
            request.Headers.Accept.ParseAdd("application/json");
            NativeHttp.SetUserAgent(request, _options.UserAgent);
            if (!string.IsNullOrEmpty(credentials.AccountId)) request.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", credentials.AccountId);
            using var deadline = NativeHttp.Deadline(ct, _options.RequestTimeout);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = await NativeHttp.ReadJsonAsync(response, NativeJsonContext.Default.CodexUsageResponse, deadline.Token).ConfigureAwait(false);
                var result = body == null ? null : Map(body, _clock.GetUtcNow());
                if (result == null) return Fail(NativeUsageStatus.Failed, status, "Codex usage response had no usage windows.") with { NetworkCalls = 1 };
                var count = NativeLimitParser.CodexResetCount(body!);
                var (rows, list) = await ReadResetCreditsAsync(credentials, count, ct).ConfigureAwait(false);
                result = result with { BankedResets = NativeLimitParser.CodexResets(count, rows), NetworkCalls = list is "kept" or "skipped" ? 1 : 2 };
                LogOptionalFields(body!, count, list, result);
                return result;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var limitedAt = _clock.GetUtcNow();
                var limited = _rateLimit.Remember(
                    Fail(NativeUsageStatus.RateLimited, status, "Codex usage is rate limited right now.") with { NetworkCalls = 1 },
                    NativeHttp.RetryAfter(response, limitedAt), limitedAt, credentials.AccessToken);
                NativeHttp.LogRateLimited(_logger, ProviderId, limitedAt, limited.RetryAfter);
                return limited;
            }
            _logger.LogWarning("Codex usage endpoint answered {Status}", status);
            return (response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Fail(NativeUsageStatus.Unauthorized, status,
                    $"Codex rejected the Windows sign-in (HTTP {status}). Run codex login on Windows."),
                _ => Fail(NativeUsageStatus.Failed, status, $"Codex usage request failed (HTTP {status}).")
            }) with { NetworkCalls = 1 };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _failureLog.TimedOut(_logger);
            return Fail(NativeUsageStatus.Failed, null, "Codex usage request timed out.") with { NetworkCalls = 1 };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
            or FormatException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning("Codex usage request failed ({Type})", ex.GetType().Name);
            return Fail(NativeUsageStatus.Failed, null, "Codex usage request failed (network or response error).") with { NetworkCalls = 1 };
        }
    }

    /// <summary>
    /// The list of banked resets: the last one while it is current, else a second GET. Any failure only means the list is unknown: it never
    /// fails the usage read or counts as a usage rate limit. The second value says how it went, for the log line.
    /// </summary>
    private async Task<(IReadOnlyList<BankedReset>? Rows, string Outcome)> ReadResetCreditsAsync(CodexCredentials credentials, int? count, CancellationToken ct)
    {
        if (count == 0) return (null, "skipped");
        var now = _clock.GetUtcNow();
        var signIn = NativeRateLimitHold.Hash(credentials.AccessToken);
        if (_resetCredits is { } last && last.Count == count && last.SignIn.AsSpan().SequenceEqual(signIn) && now >= last.At && now - last.At < _options.ResetCreditsInterval)
            return (last.Rows, "kept");

        IReadOnlyList<BankedReset>? rows = null;
        string outcome;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _options.ResetCreditsUri);
            NativeHttp.SetBearer(request, credentials.AccessToken);
            request.Headers.Accept.ParseAdd("application/json");
            NativeHttp.SetUserAgent(request, _options.UserAgent);
            if (!string.IsNullOrEmpty(credentials.AccountId)) request.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", credentials.AccountId);
            request.Headers.TryAddWithoutValidation("OpenAI-Beta", "codex-1");
            request.Headers.TryAddWithoutValidation("Originator", "Codex Desktop");
            using var deadline = NativeHttp.Deadline(ct, _options.ResetCreditsTimeout);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            outcome = "http-" + (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = await NativeHttp.ReadJsonAsync(response, NativeJsonContext.Default.CodexResetCreditsResponse, deadline.Token).ConfigureAwait(false);
                rows = body == null ? null : NativeLimitParser.CodexResetRows(body.Credits, now);
                if (rows == null) outcome = "no-list";
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { outcome = "timeout"; }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { outcome = ex.GetType().Name; }
        _resetCredits = new(signIn, count, now, rows);
        return (rows, outcome);
    }

    /// <summary>One line per read: which optional fields the answer had, as shapes and counts, never their values (kept in app.log).</summary>
    private void LogOptionalFields(CodexUsageResponse body, int? count, string list, NativeUsageResult result)
    {
        if (!_logger.IsEnabled(LogLevel.Debug)) return;
        _logger.LogDebug("{Provider} usage fields: rate_limit_reset_credits {ResetCredits}, count given {CountGiven}, reset list {List}, resets kept {Kept}, " +
            "spend_control {SpendControl}, individual_limit {IndividualLimit}, credit limit read {LimitRead}, window lengths given {First} {Second}", ProviderId,
            NativeLimitParser.Shape(body.ResetCredits), count != null, list, result.BankedResets?.Items.Sum(i => i.Count) ?? 0,
            NativeLimitParser.Shape(body.SpendControl), NativeLimitParser.Shape(NativeLimitParser.CodexIndividualLimit(body)), result.SpendLimit != null,
            body.RateLimit?.PrimaryWindow?.LimitWindowSeconds > 0, body.RateLimit?.SecondaryWindow?.LimitWindowSeconds > 0);
    }

    public static async Task<(CodexCredentialKind Kind, CodexCredentials? Credentials)> ReadCredentialsAsync(string path, CancellationToken ct)
    {
        using var buffer = await NativeCredentialFile.ReadAsync(path, ct).ConfigureAwait(false);
        return buffer == null ? (CodexCredentialKind.Missing, null) : ParseCredentials(buffer.Span);
    }

    /// <summary>
    /// Reads tokens.access_token, tokens.account_id (or the id/access token's ChatGPT account claim), last_refresh
    /// and the access token's JWT "exp". The refresh token is skipped unread.
    /// </summary>
    public static (CodexCredentialKind Kind, CodexCredentials? Credentials) ParseCredentials(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(NativeCredentialFile.WithoutBom(json), NativeCredentialFile.ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return (CodexCredentialKind.Missing, null);
        string? access = null, accountId = null, idToken = null;
        DateTimeOffset? lastRefresh = null;
        var hasApiKey = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("tokens"u8))
            {
                reader.Read();
                if (reader.TokenType != JsonTokenType.StartObject) { reader.Skip(); continue; }
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("access_token"u8) || reader.ValueTextEquals("accessToken"u8)) { reader.Read(); access = String(ref reader); }
                    else if (reader.ValueTextEquals("account_id"u8) || reader.ValueTextEquals("accountId"u8)) { reader.Read(); accountId = String(ref reader); }
                    else if (reader.ValueTextEquals("id_token"u8) || reader.ValueTextEquals("idToken"u8)) { reader.Read(); idToken = String(ref reader); }
                    else reader.Read();
                    reader.Skip(); // steps over an object or array value whole
                }
            }
            else if (reader.ValueTextEquals("last_refresh"u8)) { reader.Read(); lastRefresh = NativeParse.ParseTimestamp(String(ref reader)); reader.Skip(); }
            else if (reader.ValueTextEquals("OPENAI_API_KEY"u8))
            {
                reader.Read();
                // Only note presence; the key itself is never materialized.
                hasApiKey = reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length > 0;
                reader.Skip();
            }
            else { reader.Read(); reader.Skip(); }
        }
        if (string.IsNullOrEmpty(access)) return (hasApiKey ? CodexCredentialKind.ApiKeyOnly : CodexCredentialKind.Missing, null);
        NativeHttp.ValidateBearerToken(access);
        accountId = NativeParse.NonEmpty(accountId) ?? NativeJwt.ReadChatGptAccountId(idToken) ?? NativeJwt.ReadChatGptAccountId(access);
        return (CodexCredentialKind.ChatGpt, new CodexCredentials(access, accountId, NativeJwt.ReadExpiry(access), lastRefresh));

        static string? String(ref Utf8JsonReader r) => r.TokenType == JsonTokenType.String ? r.GetString() : null;
    }

    /// <summary>Maps wham/usage like upstream: windows by length (300 = session, 10080 = weekly), extra limits as extra windows.</summary>
    public static NativeUsageResult? Map(CodexUsageResponse usage, DateTimeOffset now)
    {
        // A window without a length has its plan's usual one, or it would have no pace
        var first = Window(usage.RateLimit?.PrimaryWindow, usage.PlanType?.Trim().ToLowerInvariant() is "free" or "go" ? FreePlanMinutes : SessionMinutes);
        var second = Window(usage.RateLimit?.SecondaryWindow, WeeklyMinutes);
        var (primary, secondary) = Normalize(first, second);
        var extras = ExtraWindows(usage.AdditionalRateLimits);
        if (primary == null && secondary == null && extras.Count == 0) return null;
        return new NativeUsageResult
        {
            Provider = "codex",
            Source = "oauth",
            Status = NativeUsageStatus.Ok,
            // Raw plan type ("team", "plus"), as the CLI route the app uses today reports it.
            LoginMethod = NativeParse.NonEmpty(usage.PlanType),
            Primary = primary,
            Secondary = secondary,
            ExtraWindows = extras,
            SpendLimit = NativeLimitParser.CodexCreditLimit(usage),
            UpdatedAt = now
        };
    }

    /// <summary>Port of upstream CodexRateWindowNormalizer.</summary>
    public static (NativeUsageWindow? Primary, NativeUsageWindow? Secondary) Normalize(NativeUsageWindow? first, NativeUsageWindow? second)
    {
        static int Role(NativeUsageWindow w) => w.WindowMinutes switch { 300 => 1, 10080 => 2, _ => 0 }; // 1 session, 2 weekly
        return (first, second) switch
        {
            ({ } a, { } b) => (Role(a), Role(b)) switch
            {
                (2, 1) or (2, 0) => (b, a),
                _ => (a, b)
            },
            ({ } a, null) => Role(a) == 2 ? (null, a) : (a, null),
            (null, { } b) => Role(b) == 2 ? (null, b) : (b, null),
            _ => (null, null)
        };
    }

    private static NativeUsageWindow? Window(CodexWindow? window, int usualMinutes = 0)
    {
        if (window?.UsedPercent is not { } used || !double.IsFinite(used)) return null;
        var minutes = window.LimitWindowSeconds is long seconds and > 0 ? (int)Math.Min(seconds / 60, int.MaxValue) : usualMinutes;
        DateTimeOffset? resets = window.ResetAt is > 0 and < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(window.ResetAt.Value) : null;
        return new(used, minutes, resets, null);
    }

    /// <summary>Port of upstream CodexAdditionalRateLimitMapper (Spark windows get stable ids and titles).</summary>
    private static List<NativeExtraWindow> ExtraWindows(List<CodexAdditionalRateLimit?>? limits)
    {
        var result = new List<NativeExtraWindow>();
        if (limits == null) return result;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in limits)
        {
            if (entry == null) continue;
            var name = NativeParse.NonEmpty(entry.LimitName);
            var feature = NativeParse.NonEmpty(entry.MeteredFeature);
            var isSpark = (name ?? string.Empty).Contains("spark", StringComparison.OrdinalIgnoreCase) ||
                          (feature ?? string.Empty).Contains("spark", StringComparison.OrdinalIgnoreCase);
            if (isSpark)
            {
                foreach (var (snapshot, fallbackWeekly) in new[] { (entry.RateLimit?.PrimaryWindow, false), (entry.RateLimit?.SecondaryWindow, true) })
                {
                    if (Window(snapshot) is not { } w) continue;
                    var weekly = w.WindowMinutes is > 0 and <= 360 ? false : w.WindowMinutes >= 6 * 24 * 60 || fallbackWeekly;
                    var (id, title) = weekly ? ("codex-spark-weekly", "Codex Spark Weekly") : ("codex-spark", "Codex Spark 5-hour");
                    if (used.Add(id)) result.Add(new(id, title, w));
                }
                continue;
            }
            var window = Window(entry.RateLimit?.PrimaryWindow) ?? Window(entry.RateLimit?.SecondaryWindow);
            var source = feature ?? name;
            if (window == null || source == null) continue;
            var slug = NativeParse.Slug(source);
            if (slug.Length == 0 || !used.Add("codex-" + slug)) continue;
            result.Add(new("codex-" + slug, name ?? feature ?? "Codex extra limit", window));
        }
        return result;
    }

    private static NativeUsageResult Fail(NativeUsageStatus status, int? http, string message) =>
        new() { Provider = "codex", Source = "oauth", Status = status, HttpStatus = http, Message = message };
}
