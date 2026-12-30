using AgentsWinBar.Helpers;

namespace AgentsWinBar.Models;

/// <summary>
/// A discount on one plan's seat: fixed prices of its own, or a part off the list price. <paramref name="Id"/> is what settings.json keeps, so the
/// same kind of discount has the same id on every plan.
/// </summary>
public sealed record PlanDiscount(string Id, string Name, decimal? Monthly = null, decimal? Annual = null, decimal PercentOff = 0, string? Note = null)
{
    /// <summary>The month's price with this discount; null when it is not offered with this billing.</summary>
    public decimal? Apply(decimal listPrice, bool annual) => PercentOff > 0 ? listPrice * (100 - PercentOff) / 100 : annual ? Annual : Monthly;
}

/// <summary>
/// One plan in the price list, in US dollars per seat and month. <paramref name="Id"/> is what settings.json keeps. <paramref name="Annual"/> is a
/// month's part of a yearly bill. No price at all: the owner enters what they pay.
/// </summary>
/// <param name="Reported">
/// The provider's plan names that mean this plan, each as words that all have to be there ("max 20x"). Empty: the provider never says it apart from
/// a cheaper plan, so only the owner can pick it.
/// </param>
public sealed record ListedPlan(string Id, string Name, decimal? Monthly, decimal? Annual, string[] Reported)
{
    public IReadOnlyList<PlanDiscount> Discounts { get; init; } = [];

    /// <summary>The seat price is only the start of the bill, so no total can be worked out from it.</summary>
    public bool PlusUsage { get; init; }

    public bool Offers(bool annual) => (annual ? Annual : Monthly) != null;

    public decimal? ListPrice(bool annual) => annual ? Annual : Monthly;
}

/// <summary>
/// What the plans cost, copied from the providers' price pages: the only place to edit when a price changes, together with
/// <see cref="CheckedOn"/>. Before tax, US prices. A plan's id must stay the same once released, because settings.json refers to it.
/// </summary>
public static class PlanPriceList
{
    public static readonly DateOnly CheckedOn = new(2026, 12, 25);

    /// <summary>For a plan the list does not have ("Edu", "Workspace"): only the owner knows the price.</summary>
    public static readonly ListedPlan Other = new("other", "Other", null, null, []);

    // Confirmed on claude.com/pricing
    private static readonly ListedPlan[] Claude =
    [
        new("free", "Free", 0, null, ["free"]),
        new("pro", "Pro", 20, 17, ["pro"]),
        new("max", "Max", 100, null, ["max"]),
        // Accounts from before the plan was called Ultra still report the $200 plan as "Max 20x"
        new("ultra", "Ultra", 200, null, ["ultra", "max 20x"]),
        // "Claude Team" does not say which seat it is, so it means the cheaper one
        new("team-standard", "Team Standard", 25, 20, ["team"])
        {
            // Confirmed on claude.com/solutions/nonprofits, which gives one price whatever the billing
            Discounts =
            [
                new("nonprofit", "Nonprofit", 8, 8),
                new("nonprofit-access", "Nonprofit access", 3, 3, Note: "For low- and middle-income countries")
            ]
        },
        new("team-premium", "Team Premium", 125, 100, ["team premium"])
        {
            // Reported by the app's owner from their own bill; the nonprofit page has no price for a Premium seat
            Discounts = [new("nonprofit", "Nonprofit (75% off)", PercentOff: 75)]
        },
        new("enterprise", "Enterprise", null, 20, ["enterprise"]) { PlusUsage = true }
    ];

    // SECONDARY SOURCES, re-check: several sites agree, but chatgpt.com only showed Australian prices when these were collected.
    // Some also report a $500 Pro tier, which is left out.
    private static readonly ListedPlan[] Codex =
    [
        new("free", "Free", 0, null, ["free"]),
        new("go", "Go", 8, null, ["go"]),
        new("plus", "Plus", 20, null, ["plus"]),
        // "pro" does not say which tier it is, so it means the cheaper one
        new("pro-100", "Pro ($100)", 100, null, ["pro", "prolite"]),
        new("pro-200", "Pro ($200)", 200, null, []),
        // "team" and "business" do not say which seat it is, so they mean the cheaper one
        new("business-standard", "Business Standard", 25, 20, ["team", "business"])
        {
            // OpenAI's own page only says "up to 75%"; the amounts are from secondary sources. Premium seats get none.
            Discounts = [new("nonprofit", "Nonprofit", 10, 8)]
        },
        new("business-premium", "Business Premium", 125, 100, ["team premium", "business premium"])
    ];

    // SECONDARY SOURCES, re-check: US prices, not confirmed on a Google page
    private static readonly ListedPlan[] Gemini =
    [
        new("free", "Free", 0, null, ["free"]),
        new("plus", "AI Plus", 7.99m, null, ["plus"]),
        new("pro", "AI Pro", 19.99m, null, ["pro"]),
        // "Google AI Ultra" does not say which tier it is, so it means the cheaper one
        new("ultra", "AI Ultra", 99.99m, null, ["ultra"]),
        new("ultra-top", "AI Ultra top tier", 199.99m, null, [])
    ];

    // Confirmed on vercel.com/docs/ai-gateway/token-pass on 30 December 2026. Per team; monthly only. The app cannot tell Plus from the standard pass
    private static readonly ListedPlan[] Vercel =
    [
        new("token-pass", "Token Pass", 5, null, ["token pass"]),
        new("token-pass-plus", "Token Pass Plus", 20, null, ["token pass plus"])
    ];

    /// <summary>The plans of a provider, of one of its accounts ("claude:work") or of a DeepSeek route, cheapest kind first, then "Other".</summary>
    public static IReadOnlyList<ListedPlan> For(string providerId) => DeepSeekReadings.RouteKey(providerId) is { } route
        ? route == DeepSeekReadings.Key(DeepSeekRoute.Vercel) ? [.. Vercel, Other] : [Other]
        : AccountKey.Provider(providerId) switch
    {
        "claude" => [.. Claude, Other],
        "codex" => [.. Codex, Other],
        "gemini" => [.. Gemini, Other],
        _ => [Other]
    };

    /// <summary>
    /// The plan meant by the name the provider reports ("Claude Team", "plus", "Google AI Pro"): the one whose words fit best, or
    /// <see cref="Other"/> when none does.
    /// </summary>
    public static ListedPlan Detect(string providerId, string? reported)
    {
        var words = new string((reported ?? string.Empty).ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var best = (Plan: Other, Words: 0);
        foreach (var plan in For(providerId))
            foreach (var needed in plan.Reported.Select(r => r.Split(' ')))
                if (needed.Length > best.Words && needed.All(words.Contains)) best = (plan, needed.Length);
        return best.Plan;
    }
}
