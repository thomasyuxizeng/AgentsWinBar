using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// One line of the resets an account has banked: what they refill, how many, and when the next one expires ("Full reset", "2 banked",
/// "next expires in 3d 4h"). Worked out when it is drawn, so a reset that expired since the reading is no longer counted.
/// </summary>
/// <param name="Expiry">Empty when none of them expires, or it is not known.</param>
/// <param name="Emphasis">How strongly <paramref name="Expiry"/> is shown (<see cref="ChipRule.ForExpiry"/>).</param>
/// <param name="Tip">The same in full, one fact a line, for the tooltip and screen readers.</param>
/// <param name="MinutesLeft">Until the next one expires; infinite without an expiry.</param>
public sealed record BankedResetLine(string Name, string Count, string Expiry, StateEmphasis Emphasis, string Tip, double MinutesLeft = double.PositiveInfinity)
{
    /// <summary>One line a kind, in a fixed order; none when there are no resets or the provider does not say.</summary>
    /// <param name="isOld">The reading could not be refreshed since: its resets may be used by now, so none is called urgent.</param>
    public static IReadOnlyList<BankedResetLine> For(BankedResets? resets, DateTime nowUtc, bool isOld = false)
    {
        if (resets is not { Items.Count: > 0 }) return [];
        var now = DashboardValues.Utc(nowUtc);
        return resets.Items.Where(r => r.Count > 0 && (r.ExpiresAtUtc is not { } at || DashboardValues.Utc(at) > now))
            .GroupBy(r => r.Kind).OrderBy(g => Order(g.Key)).Select(g => Line(g.Key, g.ToList(), now, isOld)).ToList();
    }

    private static BankedResetLine Line(BankedResetKind kind, IReadOnlyList<BankedReset> resets, DateTime now, bool isOld)
    {
        var (name, refills) = Words(kind);
        var count = resets.Sum(r => r.Count);
        var dated = resets.Where(r => r.ExpiresAtUtc != null).GroupBy(r => DashboardValues.Utc(r.ExpiresAtUtc!.Value)).OrderBy(g => g.Key).ToList();
        var minutes = dated.Count > 0 ? (dated[0].Key - now).TotalMinutes : double.PositiveInfinity;
        var expiry = dated.Count == 0 ? string.Empty : $"{(count > 1 ? "next expires" : "expires")} in {PaceCalculator.FormatDuration(minutes)}";
        var tip = string.Join('\n', dated.Select(g =>
                $"{(count > 1 ? $"{g.Sum(r => r.Count)} expires" : "Expires")}: in {PaceCalculator.FormatDuration((g.Key - now).TotalMinutes)} · {WindowLine.When(g.Key, TimeZoneInfo.Local)}")
            .Prepend($"Refills: {refills}").Prepend($"{name}: {count} banked"));
        return new BankedResetLine(name, $"{count} banked", expiry, isOld ? StateEmphasis.Plain : ChipRule.ForExpiry(minutes), tip, minutes);
    }

    /// <summary>In words for a card's one line: "Full reset 1 banked, expires in 3d 4h".</summary>
    public string Spoken => Expiry.Length > 0 ? $"{Name} {Count}, {Expiry}" : $"{Name} {Count}";

    private static int Order(BankedResetKind kind) => kind == BankedResetKind.Any ? int.MaxValue : (int)kind;

    private static (string Name, string Refills) Words(BankedResetKind kind) => kind switch
    {
        BankedResetKind.Full => ("Full reset", "5-hour and weekly limits"),
        BankedResetKind.Session => ("5-hour reset", "5-hour limit"),
        BankedResetKind.Weekly => ("Weekly reset", "weekly limit"),
        BankedResetKind.Fable => ("Fable reset", "Fable limit, and what Fable used of the weekly limit"),
        _ => ("Resets", "usage limits")
    };
}
