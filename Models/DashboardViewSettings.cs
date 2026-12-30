using AgentsWinBar.Helpers;

namespace AgentsWinBar.Models;

/// <summary>What the dashboard's spend card splits the period's cost by.</summary>
public enum SpendGrouping { Provider, Model, Day }

/// <summary>
/// How the dashboard is arranged and which period its costs cover, kept in settings.json under "dashboard". Files written
/// before it existed load with the default: one column per provider (Claude, Codex, Gemini, each with its accounts
/// stacked) and the last 30 days.
/// </summary>
public sealed class DashboardViewSettings
{
    /// <summary><see cref="Columns"/> value for one column per provider.</summary>
    public const int AutoColumns = 0;
    public const int MaxColumns = 4;
    public const int DefaultRangeDays = 30;

    /// <summary>The cost periods the dashboard offers, in days (1 is today).</summary>
    public static readonly IReadOnlyList<int> RangeChoices = [1, 7, 30, 90];

    /// <summary>A saved list longer than this is cut: it only ever holds a handful of accounts.</summary>
    private const int MaxCards = 64;
    public const decimal MaxPlanPrice = 100_000;

    /// <summary>0: one column per provider. 1 to <see cref="MaxColumns"/>: that many columns.</summary>
    public int Columns { get; set; }

    /// <summary>
    /// The cards the owner arranged, column by column, top to bottom. A card that is not listed (a new account) goes
    /// under its provider's other cards, or to its provider's column.
    /// </summary>
    public List<DashboardCardPlacement> Cards { get; set; } = [];

    /// <summary>The period of the cost totals, token mix, top models and daily cost chart, in days (one of <see cref="RangeChoices"/>).</summary>
    public int CostRangeDays { get; set; } = DefaultRangeDays;

    /// <summary>What the spend card splits the cost by.</summary>
    public SpendGrouping SpendBy { get; set; } = SpendGrouping.Provider;

    /// <summary>The graphs show each window's highest use day by day instead of the current window's course.</summary>
    public bool GraphsByDay { get; set; }

    /// <summary>
    /// What the owner changed about an account's plan price, by card key. A missing account pays the list price of the plan its provider reports.
    /// </summary>
    public Dictionary<string, AccountPlan> AccountPlans { get; set; } = [];

    /// <summary>A typed price a month for each provider, from files written before <see cref="AccountPlans"/>, which <see cref="Normalize"/> moves it to.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, decimal>? PlanPrices { get; set; }

    /// <summary>The "Where to work next" card, the spend card and the graphs can each be switched off while arranging.</summary>
    public bool ShowAllowances { get; set; } = true;
    public bool ShowSpend { get; set; } = true;
    public bool ShowGraphs { get; set; } = true;

    /// <summary>True when nothing was customised: provider columns, nothing hidden.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDefaultLayout => Columns == AutoColumns && Cards.Count == 0 && ShowAllowances && ShowSpend && ShowGraphs;

    /// <summary>Repairs hand-edited or malformed values: unknown cards and repeats are dropped, numbers are clamped.</summary>
    public void Normalize()
    {
        if (Columns is < AutoColumns or > MaxColumns) Columns = AutoColumns;
        if (!RangeChoices.Contains(CostRangeDays)) CostRangeDays = DefaultRangeDays;
        if (!Enum.IsDefined(SpendBy)) SpendBy = SpendGrouping.Provider;
        // A provider's old price goes to its main account, which has the same key; what was already chosen for an account wins
        AccountPlans = (AccountPlans ?? []).Concat((PlanPrices ?? []).Where(p => p.Value > 0)
                .Select(p => new KeyValuePair<string, AccountPlan>(p.Key, new AccountPlan { CustomPrice = p.Value })))
            .Select(p => (Key: CardKey(p.Key), Plan: p.Value?.Normalized())).Where(p => p.Plan != null && p.Key != null)
            .GroupBy(p => p.Key!).Take(MaxCards).ToDictionary(g => g.Key, g => g.First().Plan!);
        PlanPrices = null;
        Cards = (Cards ?? []).Where(c => c != null && CardKey(c.Id) != null)
            .Select(c => new DashboardCardPlacement
            {
                Id = CardKey(c.Id)!,
                Column = Math.Clamp(c.Column, 0, MaxColumns - 1),
                Hidden = c.Hidden
            })
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Take(MaxCards)
            .ToList();

        // An account's or a DeepSeek route's key in its stored form; null for anything else
        static string? CardKey(string? id) => id?.Trim() is not { Length: > 0 } key ? null
            : AccountKey.IsValidProvider(key) ? AccountKey.ValidateAndNormalize(key) : DeepSeekReadings.RouteKey(key);
    }
}

/// <summary>What the owner set about one account's plan price; what is left out comes from the reported plan and <see cref="PlanPriceList"/>.</summary>
public sealed record AccountPlan
{
    /// <summary>A <see cref="ListedPlan.Id"/>; null: the plan the provider reports.</summary>
    public string? Plan { get; init; }

    /// <summary>Billed by the year where the plan also has monthly billing.</summary>
    public bool Annual { get; init; }

    /// <summary>A <see cref="PlanDiscount.Id"/>; null: none.</summary>
    public string? Discount { get; init; }

    /// <summary>The owner's own price a month in US dollars, in place of the list's.</summary>
    public decimal? CustomPrice { get; init; }

    /// <summary>Left out of what the use is worth against the plans, such as an account that is not the owner's.</summary>
    public bool Excluded { get; init; }

    /// <summary>Without a price that cannot be one and with ids in their stored form; null when nothing is left.</summary>
    internal AccountPlan? Normalized()
    {
        static string? Id(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim().ToLowerInvariant();
        var plan = this with
        {
            Plan = Id(Plan), Discount = Id(Discount),
            CustomPrice = CustomPrice is >= 0 and <= DashboardViewSettings.MaxPlanPrice ? Math.Round(CustomPrice.Value, 2) : null
        };
        return plan == new AccountPlan() ? null : plan;
    }
}

/// <summary>One dashboard card's place: its column, and whether the owner hid it. Its order is its place in the list.</summary>
public sealed class DashboardCardPlacement
{
    /// <summary>The card's provider or account key: "claude", "codex", "gemini", "claude:&lt;id&gt;", "gemini:&lt;id&gt;" or "deepseek:&lt;route&gt;".</summary>
    public string Id { get; set; } = string.Empty;
    public int Column { get; set; }
    public bool Hidden { get; set; }
}
