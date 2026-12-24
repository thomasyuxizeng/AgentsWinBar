namespace AgentsWinBar.Models;

/// <summary>What a banked reset refills. <see cref="Any"/>: the provider does not name a kind (Codex).</summary>
public enum BankedResetKind { Any, Full, Session, Weekly, Fable }

/// <summary>Resets of one kind that expire together. <see cref="ExpiresAtUtc"/> is null when they do not expire or no expiry is known.</summary>
public sealed record BankedReset(BankedResetKind Kind, int Count, DateTime? ExpiresAtUtc = null);

/// <summary>
/// Limit resets the account has saved up and can still use. An empty list is a known zero; a provider that says nothing about them has no
/// <see cref="BankedResets"/> at all. Compared by content, so an unchanged reading does not redraw a card.
/// </summary>
public sealed record BankedResets
{
    public IReadOnlyList<BankedReset> Items { get; init; } = [];

    public bool Equals(BankedResets? other) => other != null && Items.SequenceEqual(other.Items);
    public override int GetHashCode() => Items.Aggregate(Items.Count, HashCode.Combine);
}

/// <summary>Which monthly limit it is.</summary>
public enum SpendLimitKind
{
    /// <summary>Claude's paid use beyond the plan.</summary>
    MonthlySpend,
    /// <summary>The credits one member of a Codex workspace may use.</summary>
    MonthlyCredits
}

/// <summary>A monthly limit on money or credits, beside the plan's usage windows.</summary>
public sealed record SpendLimit
{
    public SpendLimitKind Kind { get; init; }
    public double UsedPercent { get; init; }
    /// <summary>Null, with <see cref="Limit"/>, when the provider gives no amounts or not what they are counted in.</summary>
    public decimal? Used { get; init; }
    public decimal? Limit { get; init; }
    /// <summary>The currency of the amounts ("USD"); null when they are credits.</summary>
    public string? Currency { get; init; }
    public DateTime? ResetsAtUtc { get; init; }
}

/// <summary>A window that cannot be used because the weekly limit it counts towards is used up.</summary>
public sealed record WindowLock
{
    /// <summary>When the weekly limit resets; null when that is not known.</summary>
    public DateTime? UntilUtc { get; init; }
}
