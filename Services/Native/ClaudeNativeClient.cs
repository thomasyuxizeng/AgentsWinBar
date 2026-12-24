using System.Globalization;
using System.Net;
using System.Text.Json;
using AgentsWinBar.Models;
using Microsoft.Extensions.Logging;

namespace AgentsWinBar.Services.Native;

/// <summary>The fields of Claude Code's OAuth sign-in this reader uses. The access token never leaves this process.</summary>
public sealed record ClaudeCredentials(string AccessToken, DateTimeOffset? ExpiresAt, string? SubscriptionType, string? RateLimitTier)
{
    /// <summary>The generated ToString would print <see cref="AccessToken"/>; this one never prints a token value.</summary>
    public override string ToString() => $"ClaudeCredentials {{ ExpiresAt = {ExpiresAt:o}, SubscriptionType = {SubscriptionType} }}";
}

public sealed record ClaudeNativeOptions
{
    /// <summary>
    /// Defaults to %USERPROFILE%\.claude\.credentials.json: the default profile only, CLAUDE_CONFIG_DIR is not honored.
    /// A path set here always wins.
    /// </summary>
    public string? CredentialsPath { get; init; }
    /// <summary>Sent as "claude-code/&lt;version&gt;". Upstream detects it by running claude; we never run it.</summary>
    public string ClaudeCodeVersion { get; init; } = "2.1.0";
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Serve the last good reading for this long without calling (the WSL shim uses 10 minutes).</summary>
    public TimeSpan CacheLifetime { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>
    /// When set, asked on every read instead of <see cref="CacheLifetime"/>: the app's refresh schedule decides how
    /// long a reading is served (shorter while Claude Code is in use).
    /// </summary>
    public Func<TimeSpan>? CacheLifetimeSource { get; init; }
    /// <summary>After a 429, do not call again for at least this long (or Retry-After, whichever is later).</summary>
    public TimeSpan RateLimitCooldown { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Use the last-good cache for fresh-cache hits. Failures still fall back to it.</summary>
    public bool UseFreshCache { get; init; } = true;
    /// <summary>Time zone for the upstream-style reset description ("Nov 25 at 3:00PM").</summary>
    public TimeZoneInfo? DisplayTimeZone { get; init; }
    /// <summary>
    /// Asked each time the sign-in is found expired: true lets the client have Claude Code renew it with
    /// <c>claude doctor</c> (the app's RenewClaudeSignIn setting). Null never renews.
    /// </summary>
    public Func<bool>? RenewExpiredSignIn { get; init; }
    /// <summary>Delay after the first failed renewal of an expired sign-in.</summary>
    public TimeSpan RenewalInterval { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>A renewal that has not finished by then is stopped (its whole process tree).</summary>
    public TimeSpan RenewalTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Stops in-flight renewals when the app shuts down.</summary>
    public CancellationToken ShutdownToken { get; init; }
    /// <summary>The usage endpoint (a Debug build's test hooks point it at the fake provider server).</summary>
    public Uri UsageUri { get; init; } = ClaudeNativeClient.UsageUri;

    internal string? AccountKey { get; init; }

    /// <summary>The CLI using this config folder owns renewal, even when the main account enables doctor.</summary>
    internal ClaudeNativeOptions ForAccount(FileAccount file) => this with
    {
        AccountKey = file.Key, CredentialsPath = file.CredentialPath, RenewExpiredSignIn = null
    };

    public string ResolveCredentialsPath()
    {
        if (!string.IsNullOrWhiteSpace(CredentialsPath)) return CredentialsPath;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");
    }
}

/// <summary>
/// Reads Claude plan usage from Anthropic's OAuth usage endpoint with the Windows Claude Code sign-in, read-only.
/// Port of upstream CodexBar's ClaudeOAuthUsageFetcher plus the WSL shim's 429 cooldown and 10-minute cache.
/// Never refreshes or writes the token itself. An expired token yields <see cref="NativeUsageStatus.SignInExpired"/>
/// unless renewal is on: then Claude Code is asked to run its read-only diagnostics (<c>claude doctor</c>), which
/// checks API connectivity and makes it renew and rewrite its own sign-in, and the read goes ahead with the renewed
/// token.
/// </summary>
public sealed class ClaudeNativeClient : INativeUsageClient, IRateLimitedUsageClient, INativeUsageFailureSource
{
    /// <summary>cedar_ember asks for the banked resets too. Without skip_spend, which would leave out the monthly spend.</summary>
    public static readonly Uri UsageUri = new("https://api.anthropic.com/api/oauth/usage?cedar_ember=1");
    public const string BetaHeader = "oauth-2025-04-20";
    private const int SessionMinutes = 5 * 60;
    private const int WeeklyMinutes = 7 * 24 * 60;

    private readonly HttpClient _http;
    private readonly ILogger<ClaudeNativeClient> _logger;
    private readonly ClaudeNativeOptions _options;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly IClaudeCooldownStore? _cooldownStore;
    // One live call at a time: overlapping refreshes share its answer instead of spending the rate limit twice.
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private NativeUsageResult? _lastGood;
    private DateTimeOffset _blockedUntil;
    // When the current cooldown began, so a clock that steps backward cannot stretch it.
    private DateTimeOffset _blockedSince;
    private readonly IClaudeSignInRenewer? _renewer;
    private readonly SignInRenewal<ClaudeCredentials> _renewal;
    private readonly NativeUsageFailureLog _failureLog;
    /// <summary>Set when the endpoint refused the request with its query: the plain one is sent from then on, so the usage is still read.</summary>
    private volatile bool _plainRequest;

    /// <summary>A saved cooldown further ahead than this (a damaged or hand-edited file) is shortened to it.</summary>
    public static readonly TimeSpan MaxPersistedCooldown = TimeSpan.FromHours(24);

    public ClaudeNativeClient(HttpClient http, ILogger<ClaudeNativeClient> logger, ClaudeNativeOptions? options = null,
        TimeProvider? clock = null, IClaudeCooldownStore? cooldownStore = null, IClaudeSignInRenewer? renewer = null)
    {
        _http = http;
        _logger = logger;
        _options = options ?? new ClaudeNativeOptions();
        _clock = clock ?? TimeProvider.System;
        _cooldownStore = cooldownStore;
        _renewer = renewer;
        _renewal = new(_clock, _options.RenewalInterval, credential => credential.ExpiresAt, _logger, "Claude");
        ProviderId = ProviderConstants.ValidateAndNormalize("claude");
        _failureLog = new(_options.AccountKey ?? ProviderId, _clock);
        // A cooldown saved before a restart still applies.
        if (_cooldownStore?.Load() is { } saved)
        {
            var cap = _clock.GetUtcNow() + MaxPersistedCooldown;
            _blockedUntil = saved > cap ? cap : saved;
            _blockedSince = _clock.GetUtcNow();
            if (_blockedUntil > _clock.GetUtcNow())
                _logger.LogInformation("Claude usage cooldown restored; not calling until {Until:o}", _blockedUntil);
        }
    }

    public string ProviderId { get; }
    NativeUsageFailureLog INativeUsageFailureSource.FailureLog => _failureLog;

    /// <summary>When the client will call the endpoint again after a 429 (MinValue when not blocked).</summary>
    public DateTimeOffset BlockedUntil { get { lock (_gate) return _blockedUntil; } }

    public DateTimeOffset? RateLimitedUntil
    {
        get
        {
            var now = _clock.GetUtcNow();
            lock (_gate)
            {
                if (_blockedUntil <= now) return null;
                // The clock stepped back since the cooldown began: keep its length, and store the shift as a read
                // does, so asking again later (each schedule wake-up) cannot push the end forward again.
                if (now < _blockedSince)
                {
                    var length = _blockedUntil - _blockedSince;
                    _blockedUntil = now + (length > MaxPersistedCooldown ? MaxPersistedCooldown : length);
                    _blockedSince = now;
                }
                return _blockedUntil;
            }
        }
    }

    public async Task<NativeUsageResult> FetchAsync(CancellationToken ct = default)
    {
        if (TryAnswerWithoutCalling() is { } quick) return quick;
        await _fetchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A caller that held the gate may have refreshed the cache or hit a 429 while this one waited.
            if (TryAnswerWithoutCalling() is { } cached) return cached;
            var result = await FetchLiveAsync(ct).ConfigureAwait(false);
            _failureLog.Observe(result, _logger);
            return result;
        }
        finally { _fetchGate.Release(); }
    }

    /// <summary>The fresh cache or the 429 cooldown answer, when either applies; null when a live read is needed.</summary>
    private NativeUsageResult? TryAnswerWithoutCalling()
    {
        var now = _clock.GetUtcNow();
        NativeUsageResult? lastGood;
        DateTimeOffset blockedUntil;
        lock (_gate)
        {
            // The clock stepped back since the cooldown began: keep its length, not its end time.
            if (now < _blockedSince && _blockedUntil > now)
            {
                var length = _blockedUntil - _blockedSince;
                _blockedUntil = now + (length > MaxPersistedCooldown ? MaxPersistedCooldown : length);
                _blockedSince = now;
            }
            lastGood = _lastGood;
            blockedUntil = _blockedUntil;
        }

        // 1. Fresh cache: answer immediately (the shim's 10-minute cache), unless a window has reset since or the
        // clock has stepped back past the reading.
        var cacheLifetime = _options.CacheLifetimeSource?.Invoke() ?? _options.CacheLifetime;
        if (_options.UseFreshCache && lastGood?.UpdatedAt is { } updated && now >= updated && now - updated < cacheLifetime &&
            !NativeLastGood.HasPastReset(lastGood, now))
            return lastGood with { Cached = true, CacheUpdatedAt = updated, NetworkCalls = 0 };

        // 2. 429 cooldown: never call; serve the last good reading if any.
        if (blockedUntil > now)
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.RateLimited, 429,
                "Claude usage is rate limited right now; retrying shortly.") with { RetryAfter = blockedUntil });
        return null;
    }

    private async Task<NativeUsageResult> FetchLiveAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        NativeUsageResult? lastGood;
        lock (_gate) lastGood = _lastGood;

        // 3. Sign-in (read-only).
        ClaudeCredentials? credentials;
        try
        {
            credentials = await ReadCredentialsAsync(_options.ResolveCredentialsPath(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _logger.LogWarning("Claude sign-in file could not be read ({Type})", ex.GetType().Name);
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.Failed, null, "The Claude sign-in file could not be read."));
        }
        _renewal.ObserveExpiry(credentials?.ExpiresAt);
        if (credentials == null)
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.SignInMissing, null,
                "Not signed in to Claude on Windows. Sign in to Claude Code on Windows."));
        if (credentials.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            // Claude Code renews its own sign-in when running claude doctor; the app never writes the file itself.
            if (await TryRenewSignInAsync(expiresAt, ct).ConfigureAwait(false) is { } renewed)
            {
                credentials = renewed;
            }
            else
            {
                var ago = now - expiresAt;
                // Only worth saying (and probing PATH for) when background renewal is on.
                var manualRenewal = RenewalEnabled() && _renewer!.HasNpmShimOnly()
                    ? "This Claude Code install cannot be renewed in the background. "
                    : string.Empty;
                return FromCacheOr(lastGood, Fail(NativeUsageStatus.SignInExpired, null,
                    $"Claude sign-in expired {NativeParse.Ago(ago)} ago. {manualRenewal}Open Claude Code on Windows to renew it.") with { ExpiredFor = ago });
            }
        }

        // 4. One GET (a second one only the first time the endpoint refuses the query).
        var calls = 1;
        try
        {
            using var deadline = NativeHttp.Deadline(ct, _options.RequestTimeout);
            var plain = _plainRequest;
            var answer = await SendAsync(credentials, plain, deadline.Token).ConfigureAwait(false);
            if (!plain && answer.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            {
                answer.Dispose();
                calls++;
                answer = await SendAsync(credentials, plain: true, deadline.Token).ConfigureAwait(false);
                _plainRequest = answer.IsSuccessStatusCode;
            }
            using var response = answer;
            var status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = await NativeHttp.ReadJsonAsync(response, NativeJsonContext.Default.ClaudeUsageResponse, deadline.Token).ConfigureAwait(false);
                var result = body == null ? null : Map(body, credentials, _clock.GetUtcNow(), _options.DisplayTimeZone ?? TimeZoneInfo.Local);
                if (result == null)
                    return FromCacheOr(lastGood, Fail(NativeUsageStatus.Failed, status, "Claude usage response had no usage windows.") with { NetworkCalls = calls });
                result = result with { NetworkCalls = calls };
                LogOptionalFields(body!);
                lock (_gate) { _lastGood = result; _blockedUntil = DateTimeOffset.MinValue; _blockedSince = DateTimeOffset.MinValue; }
                return result;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var callNow = _clock.GetUtcNow();
                var candidate = callNow + _options.RateLimitCooldown;
                var retryAfter = NativeHttp.RetryAfter(response, callNow);
                if (retryAfter > candidate) candidate = retryAfter.Value;
                // A cooldown never runs longer than a day, whatever the header asked for.
                if (candidate > callNow + MaxPersistedCooldown) candidate = callNow + MaxPersistedCooldown;
                DateTimeOffset blockedUntil;
                lock (_gate)
                {
                    if (candidate > _blockedUntil) { _blockedUntil = candidate; _blockedSince = callNow; }
                    blockedUntil = _blockedUntil;
                }
                _logger.LogWarning("{Provider} usage endpoint answered 429; cooling down {CooldownSeconds:0} s until {Until:o}",
                    _options.AccountKey ?? ProviderId, Math.Max(0, (blockedUntil - callNow).TotalSeconds), blockedUntil);
                if (_cooldownStore != null) await _cooldownStore.SaveAsync(blockedUntil, CancellationToken.None).ConfigureAwait(false);
                return FromCacheOr(lastGood, Fail(NativeUsageStatus.RateLimited, status,
                    "Claude usage is rate limited right now; retrying shortly.") with { RetryAfter = blockedUntil, NetworkCalls = calls });
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("Claude usage endpoint answered {Status}", status);
                return FromCacheOr(lastGood, Fail(NativeUsageStatus.Unauthorized, status,
                    $"Claude rejected the Windows sign-in (HTTP {status}). Sign in to Claude Code on Windows again.") with { NetworkCalls = calls });
            }
            _logger.LogWarning("Claude usage endpoint answered {Status}", status);
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.Failed, status, $"Claude usage request failed (HTTP {status}).") with { NetworkCalls = calls });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _failureLog.TimedOut(_logger);
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.Failed, null, "Claude usage request timed out.") with { NetworkCalls = calls });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
            or FormatException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning("Claude usage request failed ({Type})", ex.GetType().Name);
            return FromCacheOr(lastGood, Fail(NativeUsageStatus.Failed, null, "Claude usage request failed (network or response error).") with { NetworkCalls = calls });
        }
    }

    private async Task<HttpResponseMessage> SendAsync(ClaudeCredentials credentials, bool plain, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, plain ? new Uri(_options.UsageUri.GetLeftPart(UriPartial.Path)) : _options.UsageUri);
        NativeHttp.SetBearer(request, credentials.AccessToken);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.TryAddWithoutValidation("anthropic-beta", BetaHeader);
        NativeHttp.SetUserAgent(request, "claude-code/" + _options.ClaudeCodeVersion);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    /// <summary>One line per read: which optional fields the answer had, as shapes and counts, never their values (kept in app.log).</summary>
    private void LogOptionalFields(ClaudeUsageResponse body)
    {
        if (!_logger.IsEnabled(LogLevel.Debug)) return;
        NativeLimitParser.ClaudeResets(body.CedarEmber, _clock.GetUtcNow(), out var counts);
        NativeLimitParser.ClaudeSpend(body.Spend, body.ExtraUsage, out var source);
        _logger.LogDebug("{Provider} usage fields: cedar_ember {CedarEmber}, eligible {Eligible}, grants {Grants}, usable {Usable}, next grant found {NextFound}, " +
            "spend {Spend}, extra_usage {ExtraUsage}, monthly spend from {Source}, plain request {Plain}", _options.AccountKey ?? ProviderId,
            NativeLimitParser.Shape(body.CedarEmber), NativeLimitParser.ClaudeEligible(body.CedarEmber), counts.Grants, counts.Usable, counts.NextFound,
            NativeLimitParser.Shape(body.Spend), NativeLimitParser.Shape(body.ExtraUsage), source, _plainRequest);
    }

    private Task<ClaudeCredentials?> TryRenewSignInAsync(DateTimeOffset expiry, CancellationToken ct) =>
        !_options.ShutdownToken.IsCancellationRequested && RenewalEnabled()
            ? _renewal.TryRenewAsync(expiry, RenewAndReadAsync, ct)
            : Task.FromResult<ClaudeCredentials?>(null);

    /// <summary>Whether the app may have Claude Code renew an expired sign-in (a renewer exists and the setting is on).</summary>
    private bool RenewalEnabled() => _renewer != null && _options.RenewExpiredSignIn?.Invoke() == true;

    private async Task<(ClaudeCredentials? Credential, SignInRenewalRun? Run)> RenewAndReadAsync()
    {
        if (await RenewAsync().ConfigureAwait(false) is not { } run) return (null, null);
        try
        {
            return (await ReadCredentialsAsync(_options.ResolveCredentialsPath(), CancellationToken.None).ConfigureAwait(false), run);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _logger.LogInformation("Claude sign-in file could not be read after renewal ({Type})", ex.GetType().Name);
            return (null, run);
        }
    }

    private async Task<SignInRenewalRun?> RenewAsync()
    {
        try
        {
            var executable = _renewer!.FindClaudeExecutable();
            if (_renewal.ObserveExecutable(executable != null))
                _logger.LogWarning("Claude Code was not found; the expired Claude sign-in was not renewed");
            if (executable == null)
            {
                return null;
            }
            var run = await _renewer.RunDoctorAsync(executable, _options.RenewalTimeout, _options.ShutdownToken).ConfigureAwait(false);
            return new(run.ExitCode, run.Duration, run.TimedOut);
        }
        catch (OperationCanceledException) when (_options.ShutdownToken.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Claude sign-in renewal could not run ({Type})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Reads only the "claudeAiOauth" object of Claude Code's credential file; every other key (other tokens) is
    /// skipped unread. Returns null when the file or the object or its access token is missing.
    /// </summary>
    public static async Task<ClaudeCredentials?> ReadCredentialsAsync(string path, CancellationToken ct)
    {
        using var buffer = await NativeCredentialFile.ReadAsync(path, ct).ConfigureAwait(false);
        return buffer == null ? null : ParseCredentials(buffer.Span);
    }

    public static ClaudeCredentials? ParseCredentials(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(NativeCredentialFile.WithoutBom(json), NativeCredentialFile.ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!reader.ValueTextEquals("claudeAiOauth"u8)) { reader.Read(); reader.Skip(); continue; }
            reader.Read();
            if (reader.TokenType != JsonTokenType.StartObject) return null;
            string? token = null, subscription = null, tier = null;
            DateTimeOffset? expires = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("accessToken"u8)) { reader.Read(); token = reader.TokenType == JsonTokenType.String ? reader.GetString() : null; }
                else if (reader.ValueTextEquals("expiresAt"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var ms) && double.IsFinite(ms) && ms > 0 && ms < 253402300799000)
                        expires = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
                }
                else if (reader.ValueTextEquals("subscriptionType"u8)) { reader.Read(); subscription = reader.TokenType == JsonTokenType.String ? reader.GetString() : null; }
                else if (reader.ValueTextEquals("rateLimitTier"u8)) { reader.Read(); tier = reader.TokenType == JsonTokenType.String ? reader.GetString() : null; }
                else reader.Read();
                // An object or array value (of a known field too) is stepped over whole; a plain value needs nothing.
                reader.Skip();
            }
            if (string.IsNullOrEmpty(token)) return null;
            NativeHttp.ValidateBearerToken(token);
            return new ClaudeCredentials(token, expires, subscription, tier);
        }
        return null;
    }

    /// <summary>Maps a usage response like upstream's mapOAuthUsage. Null when no window is present.</summary>
    public static NativeUsageResult? Map(ClaudeUsageResponse usage, ClaudeCredentials credentials, DateTimeOffset now, TimeZoneInfo zone)
    {
        var primary = Window(usage.FiveHour, SessionMinutes, zone);
        var weekly = Window(usage.SevenDay, WeeklyMinutes, zone) ?? Window(usage.SevenDayOAuthApps, WeeklyMinutes, zone);
        var modelSpecific = Window(usage.SevenDaySonnet, WeeklyMinutes, zone) ?? Window(usage.SevenDayOpus, WeeklyMinutes, zone);

        var extras = new List<NativeExtraWindow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var limit in usage.Limits ?? [])
        {
            if (limit is not { Group: "weekly", Kind: "weekly_scoped" }) continue;
            if (limit.Percent.ValueKind != JsonValueKind.Number || !limit.Percent.TryGetDouble(out var percent) || !double.IsFinite(percent)) continue;
            var name = NativeParse.NonEmpty(limit.Scope?.Model?.DisplayName);
            if (name == null) continue;
            var modelId = NativeParse.NonEmpty(limit.Scope?.Model?.Id);
            if (NativeParse.Slug(name) == "all-models" || modelId != null && IsAllModelsSlug(NativeParse.Slug(modelId)))
                continue;
            var slug = NativeParse.Slug(modelId ?? name);
            if (slug.Length == 0 || !seen.Add("claude-weekly-scoped-" + slug)) continue;
            var resets = limit.ResetsAt.ValueKind == JsonValueKind.String ? NativeParse.ParseTimestamp(limit.ResetsAt.GetString()) : null;
            extras.Add(new("claude-weekly-scoped-" + slug, name + " only",
                new(percent, WeeklyMinutes, resets, resets is { } r ? ResetDescription(r, zone) : null)));
        }
        if (Window(usage.AnyRoutines, WeeklyMinutes, zone) is { } routines)
            extras.Add(new("claude-routines", "Daily Routines", routines));

        if (primary == null && weekly == null && modelSpecific == null && !extras.Any(e => e.Id.StartsWith("claude-weekly-scoped-", StringComparison.Ordinal)))
            return null;

        return new NativeUsageResult
        {
            Provider = "claude",
            Source = "oauth",
            Status = NativeUsageStatus.Ok,
            LoginMethod = LoginMethod(credentials.SubscriptionType, credentials.RateLimitTier),
            Primary = primary,
            Secondary = weekly,
            Tertiary = modelSpecific,
            ExtraWindows = extras,
            BankedResets = NativeLimitParser.ClaudeResets(usage.CedarEmber, now, out _),
            SpendLimit = NativeLimitParser.ClaudeSpend(usage.Spend, usage.ExtraUsage, out _),
            UpdatedAt = now
        };
    }

    /// <summary>Port of upstream ClaudePlan.oauthLoginMethod: "Claude Max 20x", "Claude Pro", ...</summary>
    public static string? LoginMethod(string? subscriptionType, string? rateLimitTier)
    {
        var plan = PlanFromWords(Words(subscriptionType)) ?? PlanFromTier(rateLimitTier);
        if (plan == null) return null;
        if (plan == "Max")
        {
            var words = Words(rateLimitTier);
            var index = words.IndexOf("max");
            if (index >= 0 && index + 1 < words.Count && words[index + 1] is [.., 'x'] multiplier &&
                int.TryParse(multiplier.AsSpan(0, multiplier.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return $"Claude Max {multiplier}";
        }
        return "Claude " + plan;

        static string? PlanFromWords(List<string> words) =>
            words.Contains("max") ? "Max" : words.Contains("pro") ? "Pro" : words.Contains("team") ? "Team" :
            words.Contains("enterprise") ? "Enterprise" : words.Contains("ultra") ? "Ultra" : null;

        static string? PlanFromTier(string? tier)
        {
            var t = (tier ?? string.Empty).Trim().ToLowerInvariant();
            return t.Contains("max") ? "Max" : t.Contains("pro") ? "Pro" : t.Contains("team") ? "Team" : t.Contains("enterprise") ? "Enterprise" : null;
        }

        static List<string> Words(string? text)
        {
            var words = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (var c in (text ?? string.Empty).Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) current.Append(c);
                else if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
            }
            if (current.Length > 0) words.Add(current.ToString());
            return words;
        }
    }

    private static bool IsAllModelsSlug(string slug) =>
        slug == "all-models" || slug.EndsWith("-all-models", StringComparison.Ordinal);

    private static NativeUsageWindow? Window(ClaudeUsageWindow? window, int minutes, TimeZoneInfo zone)
    {
        if (window?.Utilization is not { } utilization || !double.IsFinite(utilization)) return null;
        var resets = NativeParse.ParseTimestamp(window.ResetsAt);
        return new(utilization, minutes, resets, resets is { } r ? ResetDescription(r, zone) : null);
    }

    private static string ResetDescription(DateTimeOffset resetsAt, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(resetsAt, zone).ToString("MMM d 'at' h:mmtt", CultureInfo.InvariantCulture);

    private static NativeUsageResult Fail(NativeUsageStatus status, int? http, string message) =>
        new() { Provider = "claude", Source = "oauth", Status = status, HttpStatus = http, Message = message };

    /// <summary>
    /// For an expired sign-in or a transient failure, shows the last good reading when one exists (marked cached,
    /// windows that have reset since cleared) with the failure's status and message. A missing or rejected sign-in
    /// returns the failure alone and forgets the reading, as the other native clients do.
    /// </summary>
    private NativeUsageResult FromCacheOr(NativeUsageResult? lastGood, NativeUsageResult failure)
    {
        if (NativeLastGood.ServesLastGood(failure.Status))
            return NativeLastGood.FromCacheOr(lastGood, failure, _clock.GetUtcNow());
        if (failure.Status is NativeUsageStatus.SignInMissing or NativeUsageStatus.Unauthorized)
            lock (_gate) _lastGood = null;
        return failure;
    }
}
