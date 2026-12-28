using System.Text.Json;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services.Native.Cost;

namespace AgentsWinBar.Services;

public interface IDeepSeekUsageService
{
    Task<DeepSeekUsage> GetAsync(CancellationToken ct);
}

public sealed class DeepSeekUsageService : IDeepSeekUsageService
{
    public const string ProfileVariable = "CODEXBAR_DEEPSEEK_HOME";
    private readonly DeepSeekAllowanceClient? _api;
    private readonly string _home;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Transcript> _cache = [];
    private DateTimeOffset? _openCodeChecked;
    private DeepSeekLimit? _openCodeLimit;

    private sealed record Transcript(string Path, long Length, DateTime Modified, DeepSeekRoute Route,
        Dictionary<string, DeepSeekRequest> Rows, bool Partial);

    public DeepSeekUsageService(string? profile = null, TimeProvider? clock = null)
        : this(profile, clock, profile == null ? new DeepSeekAllowanceClient() : null) { }

    internal DeepSeekUsageService(string? profile, TimeProvider? clock, DeepSeekAllowanceClient? api)
    {
        _api = api;
        _home = profile ?? Environment.GetEnvironmentVariable(ProfileVariable)
            ?? Environment.GetEnvironmentVariable(ProfileVariable, EnvironmentVariableTarget.User)
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _clock = clock ?? TimeProvider.System;
    }

    public Task<DeepSeekUsage> GetAsync(CancellationToken ct) => Task.Run(async () =>
    {
        var readings = _api == null ? [] : await _api.ReadAsync(_clock.GetUtcNow(), ct).ConfigureAwait(false);
        return ReadLocal(readings, ct);
    }, ct);

    private DeepSeekUsage ReadLocal(DeepSeekReading[] readings, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var hits = new Dictionary<DeepSeekRoute, DeepSeekLimit>();
            var tracker = TryRead(() => ReadTracker(hits));
            var results = new List<DeepSeekMeter>();
            var sessions = new Dictionary<Guid, DeepSeekRoute>();
            var incomplete = new HashSet<DeepSeekRoute>();
            var mapped = TryRead(() => FindSessions(now, sessions, incomplete, ct));
            foreach (var route in Enum.GetValues<DeepSeekRoute>())
            {
                var hit = hits.GetValueOrDefault(route);
                if (route == DeepSeekRoute.OpenCode)
                {
                    var rows = new List<DeepSeekRequest>();
                    var ok = TryRead(() => ReadOpenCode(now, rows, ct));
                    if (ok && _openCodeLimit != null && (hit == null || _openCodeLimit.HitUtc >= hit.HitUtc))
                        hit = _openCodeLimit;
                    results.Add(DeepSeekUsageCalculator.Build(route, now, rows,
                        ok ? DeepSeekSourceState.Available : DeepSeekSourceState.Unavailable, tracker || ok, hit));
                    continue;
                }

                var unique = new Dictionary<string, DeepSeekRequest>();
                var files = 0;
                var partial = incomplete.Contains(route);
                if (mapped)
                {
                    foreach (var (id, owner) in sessions)
                    {
                        if (owner != route) continue;
                        if (!_cache.TryGetValue(id, out var file)) { partial = true; continue; }
                        files++;
                        partial |= file.Partial;
                        foreach (var row in file.Rows) unique[row.Key] = row.Value;
                    }
                }
                var state = files == 0 ? DeepSeekSourceState.Unavailable :
                    partial ? DeepSeekSourceState.Partial : DeepSeekSourceState.Available;
                results.Add(DeepSeekUsageCalculator.Build(route, now, unique.Values, state, tracker, hit,
                    readings.FirstOrDefault(r => r.Route == route)));
            }
            return new DeepSeekUsage(now, results);
        }
    }

    private static bool TryRead(Action read)
    {
        try { read(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or ArgumentException or InvalidOperationException or FormatException) { return false; }
    }

    private void ReadTracker(Dictionary<DeepSeekRoute, DeepSeekLimit> hits)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_home, ".claude/state/provider-limits.json")));
        foreach (var route in Enum.GetValues<DeepSeekRoute>())
        {
            if (!doc.RootElement.TryGetProperty(route.ToString().ToLowerInvariant(), out var entry)) continue;
            var at = entry.GetProperty("at").GetDateTimeOffset().ToUniversalTime();
            DateTimeOffset? until = entry.TryGetProperty("until", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetDateTimeOffset().ToUniversalTime() : null;
            hits[route] = new(at, until, !entry.TryGetProperty("reported", out var reported) || reported.ValueKind != JsonValueKind.True);
        }
    }

    private void ReadOpenCode(DateTimeOffset now, List<DeepSeekRequest> rows, CancellationToken ct)
    {
        // Revisit the measured two-hour interval for messages finalized in place. Older errors
        // only need scanning on first read or after a gap. time_created is indexed.
        var oldest = now.AddDays(-7);
        var since = _openCodeChecked is { } last && last <= now && last.AddHours(-2) > oldest
            ? last.AddHours(-2) : oldest;
        var hit = since > oldest && _openCodeLimit?.HitUtc >= oldest ? _openCodeLimit : null;
        using var db = new CostIndexDatabase(Path.Combine(_home, ".local/share/opencode/opencode.db"), readOnly: true);
        using var q = db.Prepare("""
            SELECT time_created, json_extract(data,'$.error.type'), json_extract(data,'$.error.retryAfterMs'),
                   json_extract(data,'$.tokens.input'), json_extract(data,'$.tokens.cache.read'),
                   json_extract(data,'$.tokens.cache.write'), json_extract(data,'$.tokens.output'),
                   json_extract(data,'$.tokens.reasoning')
            FROM session_message
            WHERE time_created BETWEEN ? AND ? AND type='assistant' AND json_valid(data)
              AND json_extract(data,'$.model.id') IN ('deepseek-v4.1-flash-free','opencode/deepseek-v4.1-flash-free')
            ORDER BY time_created
            """);
        q.Bind(1, since.ToUnixTimeMilliseconds());
        q.Bind(2, now.ToUnixTimeMilliseconds());
        while (q.Step())
        {
            ct.ThrowIfCancellationRequested();
            var at = DateTimeOffset.FromUnixTimeMilliseconds(q.Number(0));
            var error = q.Text(1);
            if (error == "provider.free-limit")
            {
                var estimated = q.Text(2).Length == 0;
                var until = estimated ? at.AddMinutes(75) : at.AddMilliseconds(q.Number(2));
                if (hit?.UntilUtc > until) { until = hit.UntilUtc.Value; estimated = hit.UntilEstimated; }
                hit = new(at, until, estimated);
            }
            else if (error.Length == 0 && at >= now.AddHours(-2) && q.Number(3) + q.Number(4) + q.Number(5) + q.Number(6) > 0)
                rows.Add(new(at, q.Number(3), q.Number(4), q.Number(5), q.Number(6), q.Number(7)));
        }
        _openCodeLimit = hit;
        _openCodeChecked = now;
    }

    private void FindSessions(DateTimeOffset now, Dictionary<Guid, DeepSeekRoute> sessions,
        HashSet<DeepSeekRoute> incomplete, CancellationToken ct)
    {
        var conflicts = new HashSet<Guid>();
        using (var db = new CostIndexDatabase(Path.Combine(_home, ".t3/userdata/statev2.sqlite"), readOnly: true))
        using (var q = db.Prepare("""
            SELECT provider_instance_id, json_extract(payload_json,'$.nativeThreadRef.nativeId')
            FROM orchestration_v2_projection_provider_threads
            WHERE (provider_instance_id IN ('claudeTokenharbor','claudeDlnew') AND updated_at >= ?)
               OR (provider_instance_id = 'claudeVercel' AND updated_at >= ?)
            """))
        {
            q.Bind(1, now.AddDays(-7).UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            q.Bind(2, DeepSeekUsageCalculator.MonthStart(now).UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            while (q.Step())
            {
                var route = q.Text(0) switch
                {
                    "claudeTokenharbor" => DeepSeekRoute.TokenHarbor,
                    "claudeDlnew" => DeepSeekRoute.Dlnew,
                    _ => DeepSeekRoute.Vercel
                };
                // A reused native session with conflicting owners cannot be attributed by model.
                if (!Guid.TryParse(q.Text(1), out var id) || conflicts.Contains(id))
                {
                    incomplete.Add(route);
                    continue;
                }
                if (!sessions.TryAdd(id, route) && sessions[id] != route)
                {
                    incomplete.Add(route);
                    incomplete.Add(sessions[id]);
                    conflicts.Add(id);
                    sessions.Remove(id);
                }
            }
        }

        foreach (var id in _cache.Keys.ToArray())
        {
            var file = _cache[id];
            if (!sessions.TryGetValue(id, out var route) || route != file.Route ||
                !TryRead(() => RefreshFile(id, route, file.Path, ct))) _cache.Remove(id);
        }
        var missing = sessions.Keys.Where(id => !_cache.ContainsKey(id)).ToHashSet();
        if (missing.Count == 0) return;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(_home, ".claude/projects"), "*", options))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var path in Directory.EnumerateFiles(dir, "*.jsonl", options))
            {
                if (!Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id) || !missing.Remove(id)) continue;
                TryRead(() => RefreshFile(id, sessions[id], path, ct));
                if (missing.Count == 0) return;
            }
        }
    }

    private void RefreshFile(Guid id, DeepSeekRoute route, string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (_cache.TryGetValue(id, out var prior) && prior.Length == info.Length && prior.Modified == info.LastWriteTimeUtc) return;
        var file = new Transcript(path, info.Length, info.LastWriteTimeUtc, route, [], false);
        var expected = route == DeepSeekRoute.TokenHarbor ? "deepseek-v4.1-flash:free" : "deepseek/deepseek-v4.1-flash-1214";
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (!line.Contains(expected, StringComparison.Ordinal)) continue;
            if (!TryRead(() =>
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type) || !type.ValueEquals("assistant") ||
                    !root.TryGetProperty("message", out var msg) || !msg.TryGetProperty("model", out var model) ||
                    !model.ValueEquals(expected) || !msg.TryGetProperty("usage", out var usage)) return;
                var at = root.GetProperty("timestamp").GetDateTimeOffset().ToUniversalTime();
                var key = msg.GetProperty("id").GetString();
                if (string.IsNullOrEmpty(key)) return;
                long Tokens(string name) => usage.TryGetProperty(name, out var n) ? n.GetInt64() : 0;
                // Claude emits multiple content blocks with the same message ID and cumulative usage.
                file.Rows[key] = new(at, Tokens("input_tokens"), Tokens("cache_read_input_tokens"),
                    Tokens("cache_creation_input_tokens"), Tokens("output_tokens"));
            })) file = file with { Partial = true };
        }
        _cache[id] = file;
    }
}
