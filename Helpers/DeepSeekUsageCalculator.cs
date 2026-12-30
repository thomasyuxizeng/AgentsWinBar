using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.Services.Native.Cost;

namespace AgentsWinBar.Helpers;

/// <summary>One request. Kept small, as a month can have tens of thousands.</summary>
internal readonly record struct DeepSeekRequest(long Ticks, int Input, int Read, int Write, int Output, int Reasoning)
{
    internal DeepSeekRequest(DateTimeOffset at, long input, long read, long write, long output, long reasoning = 0)
        : this(at.UtcTicks, int.CreateSaturating(input), int.CreateSaturating(read), int.CreateSaturating(write),
            int.CreateSaturating(output), int.CreateSaturating(reasoning)) { }

    internal DateTimeOffset At => new(Ticks, TimeSpan.Zero);
}

internal static class DeepSeekUsageCalculator
{
    internal static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        // Midnight in Vercel's own time zone, as its API reports the reset
        var renewal = new DateTimeOffset(now.Year, now.Month, 28, 8, 0, 0, TimeSpan.Zero);
        return now < renewal ? renewal.AddMonths(-1) : renewal;
    }

    /// <summary>List prices a million tokens (vercel.com/docs/ai-gateway/token-pass, checked 30 December 2026; a cache write counts as input). Null for a route
    /// that publishes none.</summary>
    internal static CostRates? Rates(DeepSeekRoute route) => route == DeepSeekRoute.Vercel ? new(.15m, .60m, .003m, .15m) : null;

    /// <summary>The requests' tokens and cost for each day in <paramref name="zone"/>, oldest first.</summary>
    internal static IReadOnlyList<DailyCost> Days(DeepSeekRequest[] requests, CostRates rates, string model, TimeZoneInfo zone) =>
        requests.GroupBy(r => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.At, zone).DateTime)).OrderBy(g => g.Key).Select(g =>
        {
            var tokens = g.Aggregate(new CostTokens(), (sum, r) => sum.Add(new(r.Input, r.Output, r.Read, r.Write)));
            var cost = rates.Price(tokens) ?? 0;
            return new DailyCost
            {
                Date = g.Key, TotalCost = cost, TotalTokens = tokens.Total, InputTokens = tokens.Input, OutputTokens = tokens.Output,
                CacheReadTokens = tokens.Read, CacheCreationTokens = tokens.Write,
                ModelBreakdowns = [new() { ModelName = model, TotalTokens = tokens.Total, Cost = cost }]
            };
        }).ToArray();

    /// <param name="requests">Oldest first.</param>
    internal static DeepSeekMeter Build(DeepSeekRoute route, DateTimeOffset now,
        DeepSeekRequest[] requests, DeepSeekSourceState state, bool hasLimits, DeepSeekLimit? limit,
        DeepSeekReading? api = null)
    {
        var blocked = limit?.UntilUtc > now ? limit.UntilUtc : null;
        var monday = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-((int)now.DayOfWeek + 6) % 7);
        var month = MonthStart(now);

        DeepSeekWindow Window(DeepSeekWindowKind kind, DateTimeOffset? start, DateTimeOffset? reset, bool estimated)
        {
            if (state == DeepSeekSourceState.Unavailable)
                return new(kind, start, reset, estimated, null, null);

            long count = 0, input = 0, read = 0, write = 0, output = 0, reasoning = 0;
            foreach (var row in requests)
            {
                if (start == null || row.Ticks > now.UtcTicks) break;
                if (row.Ticks < start.Value.UtcTicks) continue;
                count++;
                input += row.Input;
                read += row.Read;
                write += row.Write;
                output += row.Output;
                reasoning += row.Reasoning;
            }
            return new(kind, start, reset, estimated, new(count, input, read, write, output, reasoning),
                Estimate(kind, input, read, write, output));
        }

        // dl.new advertises 10M at 95.5% cache hits. Only 2% of cached input counts.
        static DeepSeekEstimate? Estimate(DeepSeekWindowKind kind, long input, long read, long write, long output) => kind switch
        {
            DeepSeekWindowKind.UtcWeek => new(DeepSeekUnit.CountedTokens,
                input + write + output + read * .02m, 10_000_000m * (.045m + .955m * .02m)),
            DeepSeekWindowKind.FiveHours or DeepSeekWindowKind.BillingMonth => new(DeepSeekUnit.Usd,
                Rates(DeepSeekRoute.Vercel)!.Value.Price(new(input, output, read, write))!.Value,
                kind == DeepSeekWindowKind.FiveHours ? 10 : 50),
            _ => null
        };

        // How the estimate grew, request by request. A null start gives every five-hour window in the records.
        IEnumerable<DeepSeekPoint> Course(DeepSeekWindowKind kind, DateTimeOffset? start, DateTimeOffset? reset, DateTimeOffset? after)
        {
            var first = true;
            long input = 0, read = 0, write = 0, output = 0;
            var from = start ?? month;
            foreach (var row in requests)
            {
                if (row.Ticks < from.UtcTicks) continue;
                if (row.Ticks > now.UtcTicks) break;
                if (start == null && !(row.At < reset))
                {
                    reset = row.At.AddHours(5);
                    input = read = write = output = 0;
                }
                else if (first && row.At > start && !(start <= after))
                    yield return new(start.Value, 0, reset!.Value);
                first = false;
                input += row.Input;
                read += row.Read;
                write += row.Write;
                output += row.Output;
                if (row.At <= after) continue;
                yield return new(row.At, Estimate(kind, input, read, write, output)!.Percent, reset!.Value);
            }
        }

        DeepSeekWindow FiveHours()
        {
            // Each window starts with the first observed request after the preceding window expired.
            DateTimeOffset? start = null;
            foreach (var row in requests)
                if (row.Ticks <= now.UtcTicks && row.At >= (start?.AddHours(5) ?? month)) start = row.At;
            if (start?.AddHours(5) <= now) start = null;
            return Window(DeepSeekWindowKind.FiveHours, start, start?.AddHours(5), true) with { Course = after => Course(DeepSeekWindowKind.FiveHours, null, null, after) };
        }

        DeepSeekWindow Harbor()
        {
            // A reported reset anchors the account's fixed seven-day window. Without one,
            // show recent activity only and exclude requests before a known past reset.
            var reset = limit is { UntilEstimated: false } ? limit.UntilUtc : null;
            if (reset > now)
                return Window(DeepSeekWindowKind.SevenDays, reset.Value.AddDays(-7), reset, false);
            var start = now.AddDays(-7);
            if (reset > start) start = reset.Value;
            return Window(DeepSeekWindowKind.SevenDays, start, blocked, true);
        }

        if (api?.State == DeepSeekApiState.NoPass)
            return new(route, state, hasLimits, limit, null, [], api.State, api.ReadUtc);

        if (api is { State: DeepSeekApiState.Live or DeepSeekApiState.FreeUnavailable })
        {
            var live = api.Windows.Select(w => w with
            {
                Measured = w.StartUtc == null ? null : Window(w.Kind, w.StartUtc, w.ResetUtc, false).Measured
            }).ToArray();
            // Keep historical hits, but a current provider reading supersedes a stale local lockout.
            var exhausted = live.LastOrDefault(w => w.Reported?.Exhausted == true);
            var until = exhausted?.ResetUtc;
            if (exhausted == null && live.Any(w => w.Reported?.Exhausted == null)) until = blocked;
            return new(route, state, true, limit, until, live, api.State, api.ReadUtc);
        }

        DeepSeekWindow[] windows = route switch
        {
            DeepSeekRoute.TokenHarbor => [Harbor()],
            DeepSeekRoute.OpenCode => [Window(DeepSeekWindowKind.RecentTwoHours, now.AddHours(-2),
                blocked, blocked == null || limit!.UntilEstimated)],
            DeepSeekRoute.Dlnew => [Window(DeepSeekWindowKind.UtcWeek, monday, monday.AddDays(7), false) with { Course = after => Course(DeepSeekWindowKind.UtcWeek, monday, monday.AddDays(7), after) }],
            DeepSeekRoute.Vercel => [FiveHours(), Window(DeepSeekWindowKind.BillingMonth, month, month.AddMonths(1), true)
                with { Course = after => Course(DeepSeekWindowKind.BillingMonth, month, month.AddMonths(1), after) }],
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        return new(route, state, hasLimits, limit, blocked, windows, api?.State ?? DeepSeekApiState.LocalOnly);
    }
}
