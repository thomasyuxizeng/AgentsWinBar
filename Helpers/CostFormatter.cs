using System.Globalization;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

public static class CostFormatter
{
    public static string Tokens(long tokens)
    {
        var value = Math.Max(0, tokens);
        var (divisor, suffix) = value switch
        {
            >= 1_000_000_000 => (1_000_000_000m, "B"),
            >= 1_000_000 => (1_000_000m, "M"),
            >= 1_000 => (1_000m, "K"),
            _ => (1m, "")
        };
        return (value / divisor).ToString(divisor == 1 ? "0" : "0.#", CultureInfo.InvariantCulture) + suffix;
    }

    public static string Money(decimal value, string currency = "USD") =>
        (currency == "USD" ? "$" : currency + " ") + Math.Max(0, value).ToString("#,0.00", CultureInfo.InvariantCulture);

    /// <summary>How many log entries had a known price, without the parts that are zero: "1,200 priced · 12 estimated".</summary>
    public static string Coverage(CostCoverage coverage)
    {
        var parts = new[] { (coverage.Priced, "priced"), (coverage.Unpriced, "unpriced"), (coverage.Estimated, "estimated"), (coverage.Unmetered, "unmetered") }
            .Where(p => p.Item1 > 0).Select(p => $"{p.Item1.ToString("#,0", CultureInfo.InvariantCulture)} {p.Item2}").ToList();
        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    public static string Summary(CostData data) =>
        $"Est. today {Money(data.TodayCostUSD, data.CurrencyCode)}, {Tokens(data.TodayTokens)} tokens · 30 days {Money(data.Last30DaysCostUSD, data.CurrencyCode)}, {Tokens(data.Last30DaysTokens)} tokens";

    /// <summary>The card's two rows as name, money and tokens, for aligned columns; its tooltip (<see cref="Summary"/>) says they are estimates.</summary>
    public static IReadOnlyList<(string Name, string Value, string Note)> CardRows(CostData data) =>
    [
        ("Today", Money(data.TodayCostUSD, data.CurrencyCode), $"{Tokens(data.TodayTokens)} tokens"),
        ("30 days", Money(data.Last30DaysCostUSD, data.CurrencyCode), $"{Tokens(data.Last30DaysTokens)} tokens")
    ];
}
