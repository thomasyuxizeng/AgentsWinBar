using System.Text.Json;

namespace AgentsWinBar.Services.Native;

/// <summary>Reads an additional Antigravity account's quota groups, or null when they cannot be read.</summary>
public interface IAgyUsageReader
{
    Task<QuotaSummaryResponse?> ReadAsync(CancellationToken ct);
}

/// <summary>
/// An additional account's quota from agy itself (<c>agy usage --json</c> in that account's home). Needed because
/// agy's command-line sign-in is not accepted for the Cloud Code quota calls on consumer accounts: they answer
/// placeholder quotas (every model 100% left, no reset time) while agy reports the real groups.
/// </summary>
public sealed class AgyUsageReader(string home, TimeSpan? timeout = null) : IAgyUsageReader
{
    private readonly AgyModelsRunner _runner = new(home);
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);

    public async Task<QuotaSummaryResponse?> ReadAsync(CancellationToken ct)
    {
        if (_runner.FindAgyExecutable() is not { } executable) return null;
        var json = await _runner.RunUsageJsonAsync(executable, _timeout, ct).ConfigureAwait(false);
        return json == null ? null : AgyUsageParser.Parse(json);
    }
}

/// <summary>Turns <c>agy usage --json</c> output into the quota-summary shape the Antigravity client maps.</summary>
public static class AgyUsageParser
{
    /// <summary>
    /// Reads command.data.groups[].buckets[] (id, name, description, window, remaining_fraction, reset_time).
    /// Returns null for anything else: not JSON, another command, or no group with a bucket.
    /// </summary>
    public static QuotaSummaryResponse? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.Object ||
                !command.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return null;
            var result = new List<QuotaSummaryGroup?>();
            foreach (var group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("buckets", out var buckets) ||
                    buckets.ValueKind != JsonValueKind.Array) continue;
                var list = new List<QuotaSummaryBucket?>();
                foreach (var bucket in buckets.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object) continue;
                    list.Add(new QuotaSummaryBucket
                    {
                        Id = Str(bucket, "id"),
                        Name = Str(bucket, "name"),
                        Description = Str(bucket, "description"),
                        Window = Str(bucket, "window"),
                        RemainingFraction = bucket.TryGetProperty("remaining_fraction", out var f) && f.ValueKind == JsonValueKind.Number &&
                            f.TryGetDouble(out var fraction) ? fraction : null,
                        ResetTime = Str(bucket, "reset_time")
                    });
                }
                if (list.Count > 0) result.Add(new QuotaSummaryGroup { Name = Str(group, "name"), Buckets = list });
            }
            return result.Count == 0 ? null : new QuotaSummaryResponse { Groups = result };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
