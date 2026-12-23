using System.Text.Json;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.Extensions.Logging;

namespace AgentsWinBar.Services.Native;

/// <summary>Reads usage natively and returns it as the JSON the CodexBar CLI would have printed.</summary>
public interface INativeUsageService
{
    /// <summary>
    /// Reads one provider and returns the CLI's array shape (<c>[{"provider": ...}]</c>) for it. Provider, network
    /// and sign-in failures come back inside the JSON as the CLI's error object, never as exceptions.
    /// </summary>
    /// <exception cref="ArgumentException">The provider id is not an allowed provider.</exception>
    Task<string> FetchUsageJsonAsync(string provider, CancellationToken ct = default);

    /// <summary>Reads the given providers in parallel; keyed by normalized provider id.</summary>
    Task<IReadOnlyDictionary<string, string>> FetchAllUsageJsonAsync(IReadOnlyList<string> providers, CancellationToken ct = default);
}

/// <summary>Direct typed DTO route avoiding JSON serialize-then-deserialize roundtrips in-process.</summary>
public interface INativeTypedUsageService : INativeUsageService
{
    Task<UsageDataDto> FetchUsageDtoAsync(string provider, CancellationToken ct = default);
}

/// <summary>Until when a native reader holds back after an HTTP 429 (a hint for the refresh schedule).</summary>
public interface INativeRateLimitInfo
{
    /// <summary>The end of the provider's current 429 cooldown, or null when it would be called now.</summary>
    DateTimeOffset? RateLimitedUntil(string provider);
}

/// <summary>
/// Owns the shared <see cref="HttpClient"/> from <see cref="NativeHttp"/> and the three native readers
/// ("gemini" is read through the Antigravity client).
/// </summary>
public sealed class NativeUsageService : INativeTypedUsageService, INativeRateLimitInfo, IDisposable
{
    /// <summary>
    /// Claude's last good reading is served for this long. At a 300 s refresh interval the rate-limited endpoint
    /// is then called every second refresh (every 10 minutes, like the WSL shim) instead of every third.
    /// </summary>
    public static readonly TimeSpan ClaudeCacheLifetime = TimeSpan.FromMinutes(9.5);

    private static readonly JsonElement NullElement = JsonDocument.Parse("null").RootElement.Clone();
    private readonly HttpClient? _ownedHttp;
    private readonly IReadOnlyDictionary<string, INativeUsageClient> _clients;
    private readonly ILogger<NativeUsageService> _logger;
    private readonly Func<FileAccount, INativeUsageClient>? _createAccount;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, INativeUsageClient> _accounts = new();

    internal void ConfigureAccounts(IEnumerable<FileAccount> accounts)
    {
        if (_createAccount == null) return;
        var enabled = accounts.Where(a => a.Account.IsValid).ToDictionary(a => a.Key);
        foreach (var key in _accounts.Keys)
            if (!enabled.ContainsKey(key)) _accounts.TryRemove(key, out _);
        foreach (var (key, account) in enabled)
            _accounts.GetOrAdd(key, _ => _createAccount(account));
    }

    private INativeUsageClient? Client(string key) =>
        _clients.GetValueOrDefault(key) ?? _accounts.GetValueOrDefault(key);

    /// <summary>
    /// Production constructor: one pooled HttpClient and the three Windows-sign-in readers.
    /// <paramref name="renewClaudeSignIn"/> is asked whenever Claude's sign-in is found expired (the RenewClaudeSignIn
    /// setting); null never renews. <paramref name="renewGeminiSignIn"/> does the same for agy's sign-in (the
    /// RenewGeminiSignIn setting). <paramref name="testOverrides"/> (<see cref="NativeTestOverrides.Current"/>, always
    /// null in a Release build) points the readers at a fake profile, credential and server.
    /// </summary>
    /// <param name="activityRefresh">
    /// Asked on every Claude read: true while the "Refresh faster while a tool is in use" setting is on, so Claude's
    /// cache follows the per-provider schedule (<see cref="ClaudeCacheLifetimeFor"/>). Null keeps the fixed lifetime.
    /// </param>
    public NativeUsageService(ILoggerFactory loggerFactory, Func<bool>? renewClaudeSignIn = null,
        NativeTestOverrides? testOverrides = null, Func<bool>? renewGeminiSignIn = null, CancellationToken shutdownToken = default,
        Func<bool>? activityRefresh = null)
    {
        _logger = loggerFactory.CreateLogger<NativeUsageService>();
        _ownedHttp = testOverrides?.CreateHttpClient() ?? NativeHttp.CreateClient();
        var claude = CreateClaudeOptions() with
        {
            RenewExpiredSignIn = renewClaudeSignIn, ShutdownToken = shutdownToken,
            CacheLifetimeSource = activityRefresh is null ? null : () => ClaudeCacheLifetimeFor(activityRefresh())
        };
        var codex = new CodexNativeOptions();
        var antigravity = new AntigravityNativeOptions { RenewExpiredSignIn = renewGeminiSignIn, ShutdownToken = shutdownToken };
        if (testOverrides is not null)
            (claude, codex, antigravity) = (testOverrides.Apply(claude), testOverrides.Apply(codex), testOverrides.Apply(antigravity));
        _createAccount = file => file.Provider switch
        {
            // No doctor or shared cooldown file. Only Claude Code using this folder may renew its sign-in.
            "claude" => new ClaudeNativeClient(_ownedHttp, loggerFactory.CreateLogger<ClaudeNativeClient>(), claude.ForAccount(file)),
            "gemini" => new AntigravityNativeClient(_ownedHttp, loggerFactory.CreateLogger<AntigravityNativeClient>(),
                new FileAntigravityCredentialSource(file.CredentialPath), antigravity,
                renewer: testOverrides == null ? new AgyModelsRunner(file.Account.Home) : null,
                accountKey: file.Key,
                usageReader: testOverrides == null ? new AgyUsageReader(file.Account.Home) : null),
            _ => throw new NotSupportedException()
        };
        _clients = Index([
            new ClaudeNativeClient(_ownedHttp, loggerFactory.CreateLogger<ClaudeNativeClient>(), claude,
                cooldownStore: new ClaudeCooldownFile(loggerFactory.CreateLogger<ClaudeCooldownFile>(), testOverrides?.CooldownFilePath),
                // A fake profile never starts the real Claude Code, which would renew the real sign-in.
                renewer: testOverrides?.ProfileRoot is null ? new ClaudeDoctorRunner() : null),
            new CodexNativeClient(_ownedHttp, loggerFactory.CreateLogger<CodexNativeClient>(), codex),
            new AntigravityNativeClient(_ownedHttp, loggerFactory.CreateLogger<AntigravityNativeClient>(),
                testOverrides?.CreateAntigravitySource(), antigravity,
                // A fake credential never starts the real agy, which would renew the real sign-in.
                renewer: testOverrides?.AntigravityCredentialFile is null ? new AgyModelsRunner() : null)
        ]);
        if (testOverrides is not null)
            _logger.LogWarning("Native usage readers are using the Debug test overrides (fake profile, credential or server)");
    }

    /// <summary>Test constructor: the given readers, keyed by their provider id.</summary>
    public NativeUsageService(IEnumerable<INativeUsageClient> clients, ILogger<NativeUsageService> logger,
        Func<FileAccount, INativeUsageClient>? createAccount = null)
    {
        _logger = logger;
        _clients = Index(clients);
        _createAccount = createAccount;
    }

    /// <summary>
    /// How long Claude's last reading is served: just under Claude's floor while the activity schedule is on (the
    /// schedule decides when to call, and the cache never turns a due refresh into a no-op), else the fixed lifetime.
    /// </summary>
    public static TimeSpan ClaudeCacheLifetimeFor(bool activityRefresh) =>
        activityRefresh ? ProviderRefreshPlanner.ClaudeCacheLifetime : ClaudeCacheLifetime;

    public DateTimeOffset? RateLimitedUntil(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider) || !AccountKey.IsValidProvider(provider.Trim())) return null;
        return Client(AccountKey.ValidateAndNormalize(provider)) is IRateLimitedUsageClient limited ? limited.RateLimitedUntil : null;
    }

    internal NativeUsageFailureLog? GetFailureLog(string provider) =>
        (Client(provider) as INativeUsageFailureSource)?.FailureLog;

    /// <summary>Options the app constructs the Claude reader with.</summary>
    public static ClaudeNativeOptions CreateClaudeOptions() => new() { CacheLifetime = ClaudeCacheLifetime };

    public async Task<UsageDataDto> FetchUsageDtoAsync(string provider, CancellationToken ct = default)
    {
        var normalized = AccountKey.ValidateAndNormalize(provider);
        NativeUsageResult result;
        if (Client(normalized) is not { } client)
        {
            result = Failed(normalized, "Native usage reading is not available for this provider.");
        }
        else
        {
            try
            {
                result = await client.FetchAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // The readers report failures as statuses; this only guards against a bug in one of them.
                _logger.LogWarning("Native usage read for {Provider} failed unexpectedly ({Type})", normalized, ex.GetType().Name);
                result = Failed(normalized, "Native usage read failed.");
            }
        }
        return NativeUsageDtoMapper.ToDto(result with { Provider = AccountKey.Provider(normalized) });
    }

    public async Task<string> FetchUsageJsonAsync(string provider, CancellationToken ct = default) =>
        SerializeDto(await FetchUsageDtoAsync(provider, ct).ConfigureAwait(false));

    public async Task<IReadOnlyDictionary<string, string>> FetchAllUsageJsonAsync(IReadOnlyList<string> providers, CancellationToken ct = default)
    {
        var normalized = providers.Select(ProviderConstants.ValidateAndNormalize).Distinct(StringComparer.Ordinal).ToArray();
        var texts = await Task.WhenAll(normalized.Select(p => FetchUsageJsonAsync(p, ct))).ConfigureAwait(false);
        return normalized.Zip(texts).ToDictionary(x => x.First, x => x.Second, StringComparer.Ordinal);
    }

    /// <summary>Serializes the mapped DTO in the CLI's array shape with the app's JSON context.</summary>
    public static string Serialize(NativeUsageResult result) =>
        SerializeDto(NativeUsageDtoMapper.ToDto(result));

    private static string SerializeDto(UsageDataDto dto)
    {
        // A default JsonElement cannot be written; "error": null reads back exactly like a missing error.
        if (dto.Error.ValueKind == JsonValueKind.Undefined) dto = dto with { Error = NullElement };
        return JsonSerializer.Serialize(new List<UsageDataDto> { dto }, AppJsonSerializerContext.Default.ListUsageDataDto);
    }

    public void Dispose() => _ownedHttp?.Dispose();

    private static IReadOnlyDictionary<string, INativeUsageClient> Index(IEnumerable<INativeUsageClient> clients) =>
        clients.ToDictionary(c => ProviderConstants.ValidateAndNormalize(c.ProviderId), StringComparer.Ordinal);

    private static NativeUsageResult Failed(string provider, string message) =>
        new() { Provider = provider, Source = "oauth", Status = NativeUsageStatus.Failed, Message = message };
}
