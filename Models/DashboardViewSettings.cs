namespace AgentsWinBar.Models;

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

    /// <summary>0: one column per provider. 1 to <see cref="MaxColumns"/>: that many columns.</summary>
    public int Columns { get; set; }

    /// <summary>
    /// The cards the owner arranged, column by column, top to bottom. A card that is not listed (a new account) goes
    /// under its provider's other cards, or to its provider's column.
    /// </summary>
    public List<DashboardCardPlacement> Cards { get; set; } = [];

    /// <summary>The period of the cost totals, token mix, top models and daily cost chart, in days (one of <see cref="RangeChoices"/>).</summary>
    public int CostRangeDays { get; set; } = DefaultRangeDays;

    /// <summary>True when nothing was customised: provider columns, nothing hidden.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDefaultLayout => Columns == AutoColumns && Cards.Count == 0;

    /// <summary>Repairs hand-edited or malformed values: unknown cards and repeats are dropped, numbers are clamped.</summary>
    public void Normalize()
    {
        if (Columns is < AutoColumns or > MaxColumns) Columns = AutoColumns;
        if (!RangeChoices.Contains(CostRangeDays)) CostRangeDays = DefaultRangeDays;
        Cards = (Cards ?? []).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id) && AccountKey.IsValidProvider(c.Id.Trim()))
            .Select(c => new DashboardCardPlacement
            {
                Id = AccountKey.ValidateAndNormalize(c.Id.Trim()),
                Column = Math.Clamp(c.Column, 0, MaxColumns - 1),
                Hidden = c.Hidden
            })
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Take(MaxCards)
            .ToList();
    }
}

/// <summary>One dashboard card's place: its column, and whether the owner hid it. Its order is its place in the list.</summary>
public sealed class DashboardCardPlacement
{
    /// <summary>The card's provider or account key: "claude", "codex", "gemini", "claude:&lt;id&gt;" or "gemini:&lt;id&gt;".</summary>
    public string Id { get; set; } = string.Empty;
    public int Column { get; set; }
    public bool Hidden { get; set; }
}
