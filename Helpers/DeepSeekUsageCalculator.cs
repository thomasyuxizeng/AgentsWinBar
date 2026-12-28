using AgentsWinBar.Models;
using AgentsWinBar.Services;

namespace AgentsWinBar.Helpers;

internal readonly record struct DeepSeekRequest(DateTimeOffset At, long Input, long Read, long Write,
    long Output, long Reasoning = 0);

internal static class DeepSeekUsageCalculator
{
    internal static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        // Midnight in Vercel's own time zone, as its API reports the reset
        var renewal = new DateTimeOffset(now.Year, now.Month, 28, 8, 0, 0, TimeSpan.Zero);
        return now < renewal ? renewal.AddMonths(-1) : renewal;
    }

    internal static DeepSeekMeter Build(DeepSeekRoute route, DateTimeOffset now,
        IEnumerable<DeepSeekRequest> requests, DeepSeekSourceState state, bool hasLimits, DeepSeekLimit? limit,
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
                if (start == null || row.At < start || row.At > now) continue;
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
                ((input + write) * .15m + read * .003m + output * .60m) / 1_000_000m,
                kind == DeepSeekWindowKind.FiveHours ? 10 : 50),
            _ => null
        };

        // How the estimate grew, request by request. A null start gives every five-hour window in the records.
        DeepSeekPoint[] Course(DeepSeekWindowKind kind, DateTimeOffset? start, DateTimeOffset? reset)
        {
            var points = new List<DeepSeekPoint>();
            long input = 0, read = 0, write = 0, output = 0;
            var from = start ?? month;
            foreach (var row in requests.Where(r => r.At >= from && r.At <= now).OrderBy(r => r.At))
            {
                if (start == null && !(row.At < reset))
                {
                    reset = row.At.AddHours(5);
                    input = read = write = output = 0;
                }
                else if (points.Count == 0 && row.At > start)
                    points.Add(new(start.Value, 0, reset!.Value));
                input += row.Input;
                read += row.Read;
                write += row.Write;
                output += row.Output;
                points.Add(new(row.At, Estimate(kind, input, read, write, output)!.Percent, reset!.Value));
            }
            return [.. points];
        }

        DeepSeekWindow FiveHours()
        {
            // Each window starts with the first observed request after the preceding window expired.
            DateTimeOffset? start = null;
            foreach (var row in requests.Where(r => r.At >= month && r.At <= now).OrderBy(r => r.At))
                if (start == null || row.At >= start.Value.AddHours(5)) start = row.At;
            if (start?.AddHours(5) <= now) start = null;
            return Window(DeepSeekWindowKind.FiveHours, start, start?.AddHours(5), true) with { Course = Course(DeepSeekWindowKind.FiveHours, null, null) };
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
            DeepSeekRoute.Dlnew => [Window(DeepSeekWindowKind.UtcWeek, monday, monday.AddDays(7), false) with { Course = Course(DeepSeekWindowKind.UtcWeek, monday, monday.AddDays(7)) }],
            DeepSeekRoute.Vercel => [FiveHours(), Window(DeepSeekWindowKind.BillingMonth, month, month.AddMonths(1), true)
                with { Course = Course(DeepSeekWindowKind.BillingMonth, month, month.AddMonths(1)) }],
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        return new(route, state, hasLimits, limit, blocked, windows, api?.State ?? DeepSeekApiState.LocalOnly);
    }
}
