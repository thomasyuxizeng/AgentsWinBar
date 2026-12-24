using System.Text.Json.Serialization;

namespace AgentsWinBar.Models;

/// <summary>
/// JSON serializer context for AOT-compatible serialization.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ApiCostReport))]
[JsonSerializable(typeof(ApiCostBucket))]
[JsonSerializable(typeof(ApiCostResult))]
[JsonSerializable(typeof(ApiUsageReport))]
[JsonSerializable(typeof(ApiUsageBucket))]
[JsonSerializable(typeof(ApiUsageResult))]
[JsonSerializable(typeof(ApiCacheCreation))]
[JsonSerializable(typeof(ApiKeysReport))]
[JsonSerializable(typeof(ApiOrganizationKey))]
[JsonSerializable(typeof(ApiKeyCreator))]
[JsonSerializable(typeof(ApiUsersReport))]
[JsonSerializable(typeof(ApiOrganizationUser))]
[JsonSerializable(typeof(GeminiSpendLogRowDto))]
[JsonSerializable(typeof(ResetAnimationMode))]
[JsonSerializable(typeof(CacheData))]
[JsonSerializable(typeof(UsageData))]
[JsonSerializable(typeof(UsageDataDto))]
[JsonSerializable(typeof(List<UsageDataDto>))]
[JsonSerializable(typeof(ProviderStatusDto))]
[JsonSerializable(typeof(ProviderStatus))]
[JsonSerializable(typeof(CostDataDto))]
[JsonSerializable(typeof(List<CostDataDto>))]
[JsonSerializable(typeof(CostData))]
[JsonSerializable(typeof(CostCoverage))]
[JsonSerializable(typeof(DailyCost))]
[JsonSerializable(typeof(ModelCost))]
[JsonSerializable(typeof(CostCacheFile))]
[JsonSerializable(typeof(CostLedgerFile))]
[JsonSerializable(typeof(CostLedgerDayEntry))]
[JsonSerializable(typeof(CostLedgerModelEntry))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, CostLedgerDayEntry>>))]
[JsonSerializable(typeof(Dictionary<string, CostLedgerDayEntry>))]
[JsonSerializable(typeof(List<CostLedgerModelEntry>))]
[JsonSerializable(typeof(UsageHistorySample))]
[JsonSerializable(typeof(List<UsageHistorySample>))]
[JsonSerializable(typeof(IReadOnlyList<UsageHistorySample>))]
[JsonSerializable(typeof(EarlyResetStoreFile))]
[JsonSerializable(typeof(EarlyResetEntry))]
[JsonSerializable(typeof(List<EarlyResetEntry>))]
[JsonSerializable(typeof(AgentsWinBar.Helpers.EarlyReset))]
[JsonSerializable(typeof(AgentsWinBar.Services.AlertsSentFile))]
[JsonSerializable(typeof(AgentsWinBar.Services.AlertSentEntry))]
public partial class AppJsonSerializerContext : JsonSerializerContext
{
}

/// <summary>
/// Cache data for disk persistence.
/// </summary>
public record CacheData
{
    public DateTime Timestamp { get; init; }
    public Dictionary<string, UsageData> Items { get; init; } = [];
}

/// <summary>
/// DTO for deserializing codexbar JSON output.
/// </summary>
public record UsageDataDto
{
    public string Provider { get; init; } = string.Empty;
    public string? Source { get; init; }
    public bool Cached { get; init; }
    public DateTime? CacheUpdatedAt { get; init; }
    public ProviderStatusDto? Status { get; init; }
    public UsageDto? Usage { get; init; }
    public System.Text.Json.JsonElement Error { get; init; }
    public bool AuthRequired { get; init; }
    public string? AuthError { get; init; }
    /// <summary>The stored sign-in expired and waits for the provider's own tool to renew it (native route only).</summary>
    public bool SignInExpired { get; init; }

    public UsageData ToUsageData(DateTime? fetchedAt = null)
    {
        var fetched = fetchedAt ?? DateTime.UtcNow;
        var message = Error.ValueKind == System.Text.Json.JsonValueKind.String ? Error.GetString() : null;
        int? code = null;
        string? kind = null;
        var hasError = Error.ValueKind == System.Text.Json.JsonValueKind.String ? !string.IsNullOrWhiteSpace(message) :
            Error.ValueKind is not (System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null);
        if (Error.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            if (Error.TryGetProperty("message", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String) message = m.GetString();
            if (Error.TryGetProperty("kind", out var k) && k.ValueKind == System.Text.Json.JsonValueKind.String) kind = k.GetString();
            if (Error.TryGetProperty("code", out var c))
            {
                if (c.ValueKind == System.Text.Json.JsonValueKind.Number && c.TryGetInt32(out var n)) code = n;
                else if (c.ValueKind == System.Text.Json.JsonValueKind.String && int.TryParse(c.GetString(), out n)) code = n;
            }
        }
        var authRequired = AuthRequired || Helpers.AuthFailureDetector.IsAuthFailure(Provider, code, kind, message);
        var safeMessage = Helpers.AuthFailureDetector.SanitizeMessage(message);
        return new()
        {
            Provider = Provider,
            Plan = Usage?.LoginMethod,
            Session = Usage?.Primary?.ToUsageWindow(),
            Weekly = Usage?.Secondary?.ToUsageWindow(),
            Tertiary = Usage?.Tertiary?.ToUsageWindow(),
            ExtraWindows = (Usage?.ExtraRateWindows ?? [])
                .Where(x => x.Window?.HasReading == true && !string.IsNullOrWhiteSpace(x.Title))
                .Select(x => new ExtraUsageWindow { Key = x.Id ?? string.Empty, Title = Helpers.WindowTitles.Short(x.Title), Window = x.Window!.ToUsageWindow()! })
                .ToList(),
            BankedResets = Usage?.BankedResets,
            SpendLimit = Usage?.SpendLimit,
            Status = Source,
            UsageIsCached = Cached || string.Equals(Source, "cache", StringComparison.OrdinalIgnoreCase) ||
                (!Cached && Helpers.DataAge.OldReadingUtc(fetched, Usage?.UpdatedAt ?? CacheUpdatedAt) != null),
            CacheUpdatedAt = CacheUpdatedAt,
            ServiceStatus = Status?.ToProviderStatus(),
            Error = hasError ? safeMessage ?? "Provider returned an error" : null,
            AuthRequired = authRequired,
            AuthMessage = authRequired ? Helpers.AuthFailureDetector.SanitizeMessage(AuthError ?? message) : null,
            SignInExpired = SignInExpired && !authRequired,
            UsageFetchOutcome = hasError || string.Equals(Source, "offline", StringComparison.OrdinalIgnoreCase)
                ? FetchOutcome.Failed
                : Usage?.Primary?.HasReading == true || Usage?.Secondary?.HasReading == true || Usage?.Tertiary?.HasReading == true ||
                    Usage?.ExtraRateWindows?.Any(x => x.Window?.HasReading == true && !string.IsNullOrWhiteSpace(x.Title)) == true
                    ? FetchOutcome.Success : FetchOutcome.Unavailable,
            StatusFetchOutcome = Status == null || string.IsNullOrWhiteSpace(Status.Indicator) ? FetchOutcome.Unavailable : FetchOutcome.Success,
            FetchedAt = fetched,
            DataUpdatedAt = (Usage?.UpdatedAt ?? CacheUpdatedAt) is { } updated ? Helpers.DataAge.ToUtc(updated) : null
        };
    }
}

/// <summary>Raw status strings tolerate new or missing CLI indicators.</summary>
public record ProviderStatusDto
{
    public string? Indicator { get; init; }
    public string? Description { get; init; }
    public string? Url { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public string? IncidentTitle { get; init; }
    public string? LatestUpdateText { get; init; }
    public DateTime? LatestUpdateAt { get; init; }

    public ProviderStatus ToProviderStatus() => new()
    {
        Indicator = Helpers.ProviderStatusPresentation.ParseIndicator(Indicator),
        Description = Description,
        Url = Url,
        UpdatedAt = UpdatedAt,
        IncidentTitle = IncidentTitle,
        LatestUpdateText = LatestUpdateText,
        LatestUpdateAt = LatestUpdateAt
    };
}

/// <summary>
/// DTO for usage information.
/// </summary>
public record UsageDto
{
    public string? LoginMethod { get; init; }
    public UsageWindowDto? Primary { get; init; }
    public UsageWindowDto? Secondary { get; init; }
    public UsageWindowDto? Tertiary { get; init; }
    public List<ExtraRateWindowDto>? ExtraRateWindows { get; init; }
    /// <summary>Native route only, like <see cref="SpendLimit"/>; null when unknown.</summary>
    public BankedResets? BankedResets { get; init; }
    public SpendLimit? SpendLimit { get; init; }
    public DateTime? UpdatedAt { get; init; }
}

/// <summary>
/// DTO for an additional, separately titled usage window (e.g. Antigravity's Claude and GPT quota).
/// </summary>
public record ExtraRateWindowDto
{
    public string? Id { get; init; }
    public string? Title { get; init; }
    public UsageWindowDto? Window { get; init; }
}

/// <summary>
/// DTO for usage window information.
/// </summary>
public record UsageWindowDto
{
    public double? UsedPercent { get; init; }
    public bool HasReading => UsedPercent is { } percent && double.IsFinite(percent) && percent >= 0;
    public int WindowMinutes { get; init; }
    public DateTime? ResetsAt { get; init; }
    public string? ResetDescription { get; init; }

    public UsageWindow? ToUsageWindow() => !HasReading ? null : new()
    {
        Used = (int)UsedPercent!.Value,
        ReportedPercent = UsedPercent,
        Limit = 100,
        WindowMinutes = WindowMinutes,
        ResetAt = ResetsAt,
        ResetIn = ResetDescription
    };
}
