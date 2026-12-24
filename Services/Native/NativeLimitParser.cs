using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentsWinBar.Models;

namespace AgentsWinBar.Services.Native;

/// <summary>
/// Reads the optional parts of the Claude and Codex usage answers: banked resets, the monthly spend and the monthly credit limit. All of
/// them come from undocumented fields, so every step tolerates a missing or oddly shaped value: it reads as unknown (null), never as an
/// exception and never as zero.
/// </summary>
internal static partial class NativeLimitParser
{
    [GeneratedRegex("^[a-z0-9_-]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex GrantId();

    /// <summary>What the grants held, for the log line: how many there were, how many can be used, and whether the next one was among those.</summary>
    internal readonly record struct GrantCounts(int Grants, int Usable, bool NextFound);

    /// <summary>
    /// Claude's "cedar_ember" object. Null without one or when the account is not eligible. Only grants that can be used now count, and
    /// there are none when the grant the service would use next is not among them.
    /// </summary>
    public static BankedResets? ClaudeResets(JsonElement cedarEmber, DateTimeOffset now, out GrantCounts counts)
    {
        counts = default;
        if (Property(cedarEmber, "eligible").ValueKind != JsonValueKind.True) return null;
        var list = Property(cedarEmber, "grants");
        if (list.ValueKind != JsonValueKind.Array) return null;

        var next = Text(Property(cedarEmber, "next_grant_id"));
        var usable = new List<BankedReset>();
        var nextFound = false;
        foreach (var grant in list.EnumerateArray())
        {
            if (ClaudeGrant(grant, now) is not { } reset) continue;
            usable.Add(reset);
            nextFound |= Text(Property(grant, "id")) == next;
        }
        counts = new(list.GetArrayLength(), usable.Count, nextFound);
        return new BankedResets { Items = nextFound ? usable.Where(r => r.Count > 0).ToList() : [] };
    }

    /// <summary>"true", "false" or what else "eligible" held, for the log line.</summary>
    public static string ClaudeEligible(JsonElement cedarEmber) => Property(cedarEmber, "eligible") is var eligible &&
        eligible.ValueKind is JsonValueKind.True or JsonValueKind.False ? (eligible.ValueKind == JsonValueKind.True ? "true" : "false") : Shape(eligible);

    private static BankedReset? ClaudeGrant(JsonElement grant, DateTimeOffset now)
    {
        if (Text(Property(grant, "id")) is not { } id || !GrantId().IsMatch(id) || Count(Property(grant, "resets_left")) is not { } left) return null;
        if (Property(grant, "usable_now").ValueKind != JsonValueKind.True) return null;
        if (!IsMissing(Property(grant, "paused")) && Property(grant, "paused").ValueKind != JsonValueKind.False) return null;
        return TryExpiry(Property(grant, "ends_at"), now, out var expires) ? new BankedReset(ClaudeKind(grant), left, expires) : null;
    }

    private static BankedResetKind ClaudeKind(JsonElement grant)
    {
        if (Property(grant, "gives_back_weekly").ValueKind == JsonValueKind.True) return BankedResetKind.Fable;
        switch (Text(Property(grant, "type")))
        {
            case "session": return BankedResetKind.Session;
            case "weekly": return BankedResetKind.Weekly;
            case "full": return BankedResetKind.Full;
        }
        // A type this app does not know: what it clears says the same
        var clears = Property(grant, "clears");
        if (clears.ValueKind != JsonValueKind.Array || clears.GetArrayLength() == 0) return BankedResetKind.Full;
        var names = clears.EnumerateArray().Select(Text).ToList();
        return !names.Contains("five_hour") ? BankedResetKind.Weekly
            : names.All(n => n == "five_hour") ? BankedResetKind.Session : BankedResetKind.Full;
    }

    /// <summary>
    /// Claude's paid use this month. "spend" states its currency and decimals, so its amounts are kept; "extra_usage" states neither, so
    /// only its share of the limit is.
    /// </summary>
    public static SpendLimit? ClaudeSpend(JsonElement spend, JsonElement extraUsage, out string source)
    {
        source = "none";
        if (Property(spend, "enabled").ValueKind == JsonValueKind.True)
        {
            JsonElement used = Property(spend, "used"), limit = Property(spend, "limit");
            var currency = Text(Property(used, "currency"));
            var exponent = Number(Property(used, "exponent"));
            if (currency != null && currency == Text(Property(limit, "currency")) && exponent != null && exponent == Number(Property(limit, "exponent")) &&
                Number(Property(used, "amount_minor")) is { } spent && Number(Property(limit, "amount_minor")) is { } most && Share(spent, most) is { } share)
            {
                source = "spend";
                var unit = exponent is >= 0 and <= 6 && exponent % 1 == 0 ? (decimal)Math.Pow(10, (double)exponent.Value) : (decimal?)null;
                return new SpendLimit { Kind = SpendLimitKind.MonthlySpend, UsedPercent = share, Used = spent / unit, Limit = most / unit,
                    Currency = unit == null ? null : currency.ToUpperInvariant() };
            }
        }
        if (Property(extraUsage, "is_enabled").ValueKind != JsonValueKind.True) return null;
        var percent = Number(Property(extraUsage, "used_credits")) is { } credits && Number(Property(extraUsage, "monthly_limit")) is { } monthly
            ? Share(credits, monthly) : null;
        percent ??= Percent(Property(extraUsage, "utilization"));
        if (percent is not { } known) return null;
        source = "extra_usage";
        return new SpendLimit { Kind = SpendLimitKind.MonthlySpend, UsedPercent = known };
    }

    /// <summary>
    /// The Codex member's own monthly credit limit: "spend_control.individual_limit" in the answer, or the same object at its top level or
    /// under the CLI's camel-case names.
    /// </summary>
    public static SpendLimit? CodexCreditLimit(CodexUsageResponse usage)
    {
        var limit = CodexIndividualLimit(usage);
        if (limit.ValueKind != JsonValueKind.Object) return null;
        decimal? used = Number(Property(limit, "used")), most = Number(Property(limit, "limit"));
        var percent = Percent(Property(limit, "remaining_percent", "remainingPercent")) is { } remaining ? Math.Max(0, 100 - remaining)
            : Percent(Property(limit, "used_percent", "usedPercent")) ?? (used is { } u && most is { } m ? Share(u, m) : null);
        if (percent is not { } known) return null;
        var amounts = used >= 0 && most > 0;
        return new SpendLimit
        {
            Kind = SpendLimitKind.MonthlyCredits, UsedPercent = known, Used = amounts ? used : null, Limit = amounts ? most : null,
            Currency = amounts && string.Equals(Text(Property(limit, "unit")), "usd", StringComparison.OrdinalIgnoreCase) ? "USD" : null,
            ResetsAtUtc = Time(Property(limit, "reset_at", "resets_at", "resetsAt"))?.UtcDateTime
        };
    }

    public static JsonElement CodexIndividualLimit(CodexUsageResponse usage) =>
        new[] { Property(usage.SpendControl, "individual_limit", "individualLimit"), usage.IndividualLimit, usage.IndividualLimitCamel }
            .FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);

    /// <summary>The number of banked resets the Codex usage answer itself gives; null when it does not.</summary>
    public static int? CodexResetCount(CodexUsageResponse usage) =>
        Count(Property(usage.ResetCredits, "available_count", "availableCount"));

    /// <summary>The usable rows of the Codex reset-credit list, one reset each; null when the answer has no list.</summary>
    public static IReadOnlyList<BankedReset>? CodexResetRows(JsonElement credits, DateTimeOffset now)
    {
        if (credits.ValueKind != JsonValueKind.Array) return null;
        var rows = new List<BankedReset>();
        foreach (var credit in credits.EnumerateArray())
            if (Text(Property(credit, "status")) == "available" && Text(Property(credit, "reset_type")) == "codex_rate_limits" &&
                TryExpiry(Property(credit, "expires_at"), now, out var expires))
                rows.Add(new BankedReset(BankedResetKind.Any, 1, expires));
        return rows;
    }

    /// <summary>
    /// The count from the usage answer is the newer of the two, and the list may be capped: resets missing from the list are kept without
    /// an expiry, and a list with too many rows is out of date and not used.
    /// </summary>
    public static BankedResets? CodexResets(int? count, IReadOnlyList<BankedReset>? rows)
    {
        if (count is not { } known) return rows == null ? null : new BankedResets { Items = rows };
        var listed = rows is { } r && r.Count <= known ? r : [];
        return new BankedResets { Items = listed.Count == known ? listed : [.. listed, new BankedReset(BankedResetKind.Any, known - listed.Count)] };
    }

    /// <summary>"object", "null", "missing" and so on: what a field held, for the log line.</summary>
    public static string Shape(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Undefined => "missing",
        JsonValueKind.True or JsonValueKind.False => "bool",
        var kind => kind.ToString().ToLowerInvariant()
    };

    /// <summary>The first of <paramref name="names"/> the object has; undefined when it has none or is no object.</summary>
    private static JsonElement Property(JsonElement element, params ReadOnlySpan<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var name in names)
                if (element.TryGetProperty(name, out var value)) return value;
        return default;
    }

    private static bool IsMissing(JsonElement element) => element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    private static string? Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? NativeParse.NonEmpty(element.GetString()) : null;

    private static decimal? Number(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetDecimal(out var number) => number,
        JsonValueKind.String when decimal.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
        _ => null
    };

    private static int? Count(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var count) && count >= 0 ? count : null;

    private static double? Percent(JsonElement element) => Number(element) is >= 0 and var percent ? (double)percent : null;

    private static double? Share(decimal used, decimal limit) => used >= 0 && limit > 0 ? (double)used / (double)limit * 100 : null;

    /// <summary>False for a value that is no time or has passed; true with null when there is none.</summary>
    private static bool TryExpiry(JsonElement element, DateTimeOffset now, out DateTime? expiresAtUtc)
    {
        expiresAtUtc = null;
        if (IsMissing(element)) return true;
        if (Time(element) is not { } time || time <= now) return false;
        expiresAtUtc = time.UtcDateTime;
        return true;
    }

    /// <summary>An ISO 8601 text or Unix seconds.</summary>
    private static DateTimeOffset? Time(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => NativeParse.ParseTimestamp(element.GetString()),
        JsonValueKind.Number when element.TryGetInt64(out var seconds) && seconds is > 0 and < 253402300799 => DateTimeOffset.FromUnixTimeSeconds(seconds),
        _ => null
    };
}
