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
    internal const string IndexFileName = "deepseek-requests.bin";
    // Changes with the layout of the file
    private const int IndexVersion = 1;
    private readonly DeepSeekAllowanceClient? _api;
    private readonly string _home;
    private readonly TimeProvider _clock;
    private readonly string? _index;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, DeepSeekTranscript> _cache = [];
    // What the last app run knew of transcripts not looked for yet
    private Dictionary<Guid, DeepSeekTranscript>? _saved;
    // The requests of the transcripts of a route, oldest first, until one of them changes
    private readonly Dictionary<DeepSeekRoute, DeepSeekRequest[]> _requests = [];
    // What those requests cost, for as long as they are the same
    private readonly Dictionary<DeepSeekRoute, (DeepSeekRequest[] Requests, DeepSeekSpend Spend)> _spend = [];
    // The answers of the two databases, which are asked again only once they were written to
    private DatabaseState? _openCodeState;
    private DateTimeOffset? _openCodeChecked;
    private DeepSeekLimit? _openCodeLimit;
    private DeepSeekRequest[] _openCodeRows = [];
    private (DatabaseState, string, string, string)? _sessionState;
    // Current: used within the route's allowance window. The others are read only for what they cost.
    private Dictionary<Guid, (DeepSeekRoute Route, bool Current)> _sessions = [];
    private Dictionary<DeepSeekRoute, DateTimeOffset> _firstSessions = [];
    private HashSet<DeepSeekRoute> _incomplete = [];

    /// <summary>Size and write time of a database and its write-ahead log: the same as long as nothing was written. Opening a database costs far
    /// more, as SQLite reads its whole schema and statistics.</summary>
    private readonly record struct DatabaseState(long Length, DateTime Modified, long LogLength, DateTime LogModified, Guid? Recent)
    {
        internal static DatabaseState Of(string path)
        {
            // The clock behind the write times moves in steps of up to 16 ms, so a write right after another can leave the same time.
            // Just after a write, the state equals no other.
            var settled = DateTime.UtcNow.AddSeconds(-1);
            var file = new FileInfo(path);
            var log = new FileInfo(path + "-wal");
            return new(file.Length, file.LastWriteTimeUtc, log.Exists ? log.Length : -1, log.LastWriteTimeUtc,
                file.LastWriteTimeUtc < settled && log.LastWriteTimeUtc < settled ? null : Guid.NewGuid());
        }
    }

    public DeepSeekUsageService(string? profile = null, TimeProvider? clock = null)
        : this(profile, clock, profile == null ? new DeepSeekAllowanceClient() : null, profile == null ? AppPaths.DataFile(IndexFileName) : null) { }

    /// <param name="index">Keeps what was read from the transcripts for the next app start. Null reads them all again then.</param>
    internal DeepSeekUsageService(string? profile, TimeProvider? clock, DeepSeekAllowanceClient? api, string? index = null)
    {
        _api = api;
        _index = index;
        _home = profile ?? Environment.GetEnvironmentVariable(ProfileVariable)
            ?? Environment.GetEnvironmentVariable(ProfileVariable, EnvironmentVariableTarget.User)
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>How much new transcript text makes the index worth writing again. An app start reads up to this much once more.</summary>
    internal long SaveAfterBytes { get; init; } = 16 * 1024 * 1024;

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
            var mapped = TryRead(() => { ReadSessions(now); RefreshTranscripts(ct); });
            if (_index != null && _cache.Values.Sum(f => f.Unsaved) > SaveAfterBytes) TryRead(SaveIndex);
            foreach (var route in Enum.GetValues<DeepSeekRoute>())
            {
                var hit = hits.GetValueOrDefault(route);
                if (route == DeepSeekRoute.OpenCode)
                {
                    var ok = TryRead(() => ReadOpenCode(now, ct));
                    if (ok && _openCodeLimit != null && (hit == null || _openCodeLimit.HitUtc >= hit.HitUtc))
                        hit = _openCodeLimit;
                    results.Add(DeepSeekUsageCalculator.Build(route, now, _openCodeRows,
                        ok ? DeepSeekSourceState.Available : DeepSeekSourceState.Unavailable, tracker || ok, hit));
                    continue;
                }

                var files = 0;
                var partial = _incomplete.Contains(route);
                if (mapped)
                {
                    foreach (var (id, owner) in _sessions)
                    {
                        if (owner != (route, true)) continue;
                        if (!_cache.TryGetValue(id, out var file)) { partial = true; continue; }
                        files++;
                        partial |= file.Partial;
                    }
                }
                var state = files == 0 ? DeepSeekSourceState.Unavailable :
                    partial ? DeepSeekSourceState.Partial : DeepSeekSourceState.Available;
                results.Add(DeepSeekUsageCalculator.Build(route, now, files == 0 ? [] : Requests(route), state, tracker, hit,
                    readings.FirstOrDefault(r => r.Route == route)) with { Spend = Spend(route, now, mapped) });
            }
            return new DeepSeekUsage(now, results);
        }
    }

    private DeepSeekSpend? Spend(DeepSeekRoute route, DateTimeOffset now, bool read)
    {
        var known = _spend.TryGetValue(route, out var last);
        if (!read) return known ? last.Spend with { IsStale = true } : null;
        if (DeepSeekUsageCalculator.Rates(route) is not { } rates || !_firstSessions.TryGetValue(route, out var first)) return null;
        var requests = Requests(route);
        var zone = _clock.LocalTimeZone;
        var spend = new DeepSeekSpend(known && ReferenceEquals(last.Requests, requests) ? last.Spend.Days
                : DeepSeekUsageCalculator.Days(requests, rates, DeepSeekTranscript.ModelOf(route), zone),
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(first, zone).DateTime), requests.Length, now);
        _spend[route] = (requests, spend);
        return spend;
    }

    private DeepSeekRequest[] Requests(DeepSeekRoute route)
    {
        if (_requests.TryGetValue(route, out var known)) return known;
        var files = _sessions.Where(s => s.Value.Route == route && _cache.ContainsKey(s.Key)).Select(s => _cache[s.Key].Rows).ToList();
        // A resumed session repeats the messages of the one before
        var unique = new Dictionary<long, DeepSeekRequest>(files.Sum(f => f.Count));
        foreach (var rows in files)
            foreach (var row in rows) unique[row.Key] = row.Value;
        return _requests[route] = [.. unique.Values.OrderBy(r => r.Ticks)];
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

    private void ReadOpenCode(DateTimeOffset now, CancellationToken ct)
    {
        var path = Path.Combine(_home, ".local/share/opencode/opencode.db");
        var state = DatabaseState.Of(path);
        // Revisit the measured two-hour interval for messages finalized in place. Older errors
        // only need scanning on first read or after a gap. time_created is indexed.
        var oldest = now.AddDays(-7);
        var since = _openCodeChecked is { } last && last <= now && last.AddHours(-2) > oldest
            ? last.AddHours(-2) : oldest;
        var hit = since > oldest && _openCodeLimit?.HitUtc >= oldest ? _openCodeLimit : null;
        if (state == _openCodeState && since > oldest)
        {
            _openCodeRows = Array.FindAll(_openCodeRows, r => r.At >= now.AddHours(-2));
            (_openCodeLimit, _openCodeChecked) = (hit, now);
            return;
        }
        _openCodeState = null;
        var rows = new List<DeepSeekRequest>();
        using var db = new CostIndexDatabase(path, readOnly: true);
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
        (_openCodeRows, _openCodeLimit, _openCodeChecked, _openCodeState) = ([.. rows], hit, now, state);
    }

    private void ReadSessions(DateTimeOffset now)
    {
        var path = Path.Combine(_home, ".t3/userdata/statev2.sqlite");
        static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var (week, month) = (Day(now.AddDays(-7)), Day(DeepSeekUsageCalculator.MonthStart(now)));
        // The cost scan of the other providers goes back as far. Older days are in the cost ledger.
        var costs = Day(now.AddDays(-30));
        var state = (DatabaseState.Of(path), week, month, costs);
        if (state == _sessionState) return;
        _sessionState = null;
        var sessions = new Dictionary<Guid, (DeepSeekRoute Route, bool Current)>();
        var firsts = new Dictionary<DeepSeekRoute, DateTimeOffset>();
        var incomplete = new HashSet<DeepSeekRoute>();
        var conflicts = new HashSet<Guid>();
        using var db = new CostIndexDatabase(path, readOnly: true);
        using var q = db.Prepare("""
            SELECT provider_instance_id, json_extract(payload_json,'$.nativeThreadRef.nativeId'), updated_at
            FROM orchestration_v2_projection_provider_threads
            WHERE provider_instance_id IN ('claudeTokenharbor','claudeDlnew','claudeVercel')
            """);
        while (q.Step())
        {
            var route = q.Text(0) switch
            {
                "claudeTokenharbor" => DeepSeekRoute.TokenHarbor,
                "claudeDlnew" => DeepSeekRoute.Dlnew,
                _ => DeepSeekRoute.Vercel
            };
            var used = q.Text(2);
            var priced = DeepSeekUsageCalculator.Rates(route) != null;
            if (priced && DateTimeOffset.TryParse(used, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var at) && !(firsts.TryGetValue(route, out var first) && first <= at))
                firsts[route] = at;
            var current = string.CompareOrdinal(used, route == DeepSeekRoute.Vercel ? month : week) >= 0;
            if (!current && !(priced && string.CompareOrdinal(used, costs) >= 0)) continue;
            // A reused native session with conflicting owners cannot be attributed by model.
            if (!Guid.TryParse(q.Text(1), out var id) || conflicts.Contains(id))
            {
                if (current) incomplete.Add(route);
                continue;
            }
            if (sessions.TryAdd(id, (route, current))) continue;
            var other = sessions[id];
            if (other.Route == route) sessions[id] = (route, current || other.Current);
            else
            {
                if (current) incomplete.Add(route);
                if (other.Current) incomplete.Add(other.Route);
                conflicts.Add(id);
                sessions.Remove(id);
            }
        }
        if (!sessions.SequenceEqual(_sessions)) _requests.Clear();
        (_sessions, _firstSessions, _incomplete, _sessionState) = (sessions, firsts, incomplete, state);
    }

    private void RefreshTranscripts(CancellationToken ct)
    {
        foreach (var id in _cache.Keys.ToArray())
        {
            var file = _cache[id];
            var changed = true;
            if (!_sessions.TryGetValue(id, out var owner) || owner.Route != file.Route ||
                !TryRead(() => changed = file.Refresh(ct))) _cache.Remove(id);
            if (changed) _requests.Remove(file.Route);
        }
        var missing = _sessions.Keys.Where(id => !_cache.ContainsKey(id)).ToHashSet();
        if (missing.Count == 0) return;
        if (_saved == null)
        {
            _saved = [];
            if (_index != null) TryRead(LoadIndex);
        }
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateDirectories(Path.Combine(_home, ".claude/projects"), "*", options)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.jsonl", options)))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id) || !missing.Remove(id)) continue;
            if (!_saved.Remove(id, out var file) || file.Route != _sessions[id].Route) file = new(_sessions[id].Route);
            file.Path = path;
            if (TryRead(() => file.Refresh(ct)))
            {
                _cache[id] = file;
                _requests.Remove(file.Route);
            }
            if (missing.Count == 0) break;
        }
        // The rest is of sessions that no longer count
        _saved.Clear();
    }

    private void SaveIndex()
    {
        using var content = new MemoryStream();
        using var to = new BinaryWriter(content);
        to.Write(IndexVersion);
        to.Write(_cache.Count);
        foreach (var (id, file) in _cache)
        {
            to.Write(id.ToByteArray());
            file.Write(to);
        }
        var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
        var check = CostKey.Hash(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(_index)!);
        using (var stream = File.Create(_index + ".tmp"))
        {
            stream.Write(BitConverter.GetBytes(check.First));
            stream.Write(bytes);
        }
        File.Move(_index + ".tmp", _index!, overwrite: true);
    }

    private void LoadIndex()
    {
        var bytes = File.ReadAllBytes(_index!);
        // Cut off or damaged, as after a power loss: the transcripts are read again
        if (bytes.Length < 16 || CostKey.Hash(bytes.AsSpan(8)).First != BitConverter.ToInt64(bytes)) return;
        using var from = new BinaryReader(new MemoryStream(bytes, 8, bytes.Length - 8));
        if (from.ReadInt32() != IndexVersion) return;
        for (var count = from.ReadInt32(); count > 0; count--) _saved!.Add(new(from.ReadBytes(16)), DeepSeekTranscript.Read(from));
    }
}
