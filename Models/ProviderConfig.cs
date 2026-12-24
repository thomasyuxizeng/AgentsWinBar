using System.Text.Json.Serialization;

namespace AgentsWinBar.Models;

/// <summary>
/// Configuration for a provider (user settings only).
/// </summary>
public record ProviderConfig
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsEnabled { get; set; } = true;

    /// <summary>Whether the dashboard's graphs section shows this provider's charts (on by default, also for settings saved before it existed).</summary>
    public bool ShowGraphs { get; set; } = true;
    public string? IconPath { get; init; }
    public List<ProviderAccount> AdditionalAccounts { get; set; } = [];

    /// <summary>The one account choice for both mini displays in older settings: read into the strip and overlay choices, never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompactAccountId { get; set; }

    /// <summary>Whether the taskbar strip shows this provider (shown by default, also for settings saved before it existed).</summary>
    public bool ShowOnStrip { get; set; } = true;

    /// <summary>The additional account the taskbar strip shows; null is the main account.</summary>
    public string? StripAccountId { get; set; }

    /// <summary>Whether the overlay shows this provider (shown by default, also for settings saved before it existed).</summary>
    public bool ShowOnOverlay { get; set; } = true;

    /// <summary>The additional account the overlay shows; null is the main account.</summary>
    public string? OverlayAccountId { get; set; }

    /// <summary>What <paramref name="display"/> shows for this provider. A hidden provider has no account.</summary>
    public MiniDisplayChoice GetMiniDisplay(MiniDisplay display) => display == MiniDisplay.Strip
        ? (ShowOnStrip ? MiniDisplayChoice.Account(StripAccountId) : MiniDisplayChoice.None)
        : (ShowOnOverlay ? MiniDisplayChoice.Account(OverlayAccountId) : MiniDisplayChoice.None);

    public void SetMiniDisplay(MiniDisplay display, MiniDisplayChoice choice)
    {
        if (display == MiniDisplay.Strip) (ShowOnStrip, StripAccountId) = (choice.Shown, choice.AccountId);
        else (ShowOnOverlay, OverlayAccountId) = (choice.Shown, choice.AccountId);
    }

    internal void NormalizeAccounts()
    {
        AdditionalAccounts = AccountKey.SupportsAccounts(Id)
            ? (AdditionalAccounts ?? []).Where(a => a is { IsValid: true })
                .DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(a => a.Home, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        // Older settings had one choice for both mini displays: it becomes both choices once, then is dropped
        if (CompactAccountId != null)
        {
            StripAccountId ??= CompactAccountId;
            OverlayAccountId ??= CompactAccountId;
            CompactAccountId = null;
        }
        // A removed account falls back to the main account; whether the provider is shown stays as chosen
        if (!AdditionalAccounts.Any(a => a.Id == StripAccountId)) StripAccountId = null;
        if (!AdditionalAccounts.Any(a => a.Id == OverlayAccountId)) OverlayAccountId = null;
    }

    public int Order { get; set; }

    /// <summary>
    /// Gets the default providers for MVP.
    /// </summary>
    public static IReadOnlyList<ProviderConfig> GetDefaults() =>
    [
        new ProviderConfig { Id = "claude", DisplayName = "Claude", IsEnabled = true, Order = 0 },
        new ProviderConfig { Id = "codex", DisplayName = "Codex", IsEnabled = true, Order = 1 },
        new ProviderConfig { Id = "gemini", DisplayName = "Gemini", IsEnabled = true, Order = 2 }
    ];
}

/// <summary>
/// Application constants for providers (code-managed, not user settings).
/// </summary>
public static class ProviderConstants
{
    /// <summary>
    /// Set of allowed provider IDs for security validation.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedProviders =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "claude", "codex", "gemini" };

    /// <summary>
    /// Checks if a provider ID is valid (exists in the allowed list).
    /// </summary>
    public static bool IsValidProvider(string providerId)
        => !string.IsNullOrWhiteSpace(providerId) && AllowedProviders.Contains(providerId);

    /// <summary>
    /// Validates and normalizes a provider ID.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the provider ID is invalid.</exception>
    public static string ValidateAndNormalize(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            throw new ArgumentException("Provider ID cannot be null or empty.", nameof(providerId));

        var normalized = providerId.Trim().ToLowerInvariant();
        if (!AllowedProviders.Contains(normalized))
            throw new ArgumentException($"Invalid provider: '{providerId}'", nameof(providerId));

        return normalized;
    }

    /// <summary>
    /// Gets the source argument for the WSL CodexBar CLI route.
    /// Native Windows readers use their own endpoints and do not use this argument.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the provider ID is invalid.</exception>
    public static string GetSource(string providerId)
    {
        var normalized = ValidateAndNormalize(providerId);
        return normalized switch
        {
            // The WSL route selects the Claude CLI source. The default native reader calls Anthropic's
            // OAuth usage endpoint with the Windows Claude Code sign-in and backs off after HTTP 429.
            "claude" => "cli",
            "codex" => "cli",
            "gemini" => "cli",
            _ => throw new InvalidOperationException($"Unhandled provider: {normalized}")
        };
    }
}

/// <summary>An additional sign-in for Claude Code or Antigravity. <paramref name="ShowGraphs"/> is the dashboard graphs toggle for this account.</summary>
public sealed record ProviderAccount(string Id, string Label, string Home, bool ShowGraphs = true)
{
    internal bool IsValid => AccountKey.ValidId(Id) && !string.IsNullOrWhiteSpace(Label) &&
        !Label.Contains('@') && !string.IsNullOrWhiteSpace(Home) && Path.IsPathFullyQualified(Home) && !Home.Contains('\0');

    public override string ToString() => Label;
}

/// <summary>Storage keys only. Never pass a composite key to a provider command.</summary>
internal static class AccountKey
{
    internal static bool SupportsAccounts(string provider) => provider is "claude" or "gemini";

    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 64 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static bool IsAdditional(string? key)
    {
        var separator = key?.IndexOf(':') ?? -1;
        return separator > 0 && SupportsAccounts(key![..separator].ToLowerInvariant()) && ValidId(key[(separator + 1)..]);
    }

    internal static bool IsValidProvider(string key) => ProviderConstants.IsValidProvider(key) || IsAdditional(key);

    internal static string ValidateAndNormalize(string key) =>
        IsAdditional(key) ? key.ToLowerInvariant() : ProviderConstants.ValidateAndNormalize(key);

    internal static string For(string provider, ProviderAccount account) => ValidateAndNormalize($"{provider}:{account.Id}");

    internal static string Provider(string key) => ProviderConstants.ValidateAndNormalize(IsAdditional(key) ? key[..key.IndexOf(':')] : key);
}

/// <summary>The two mini displays: the taskbar strip and the always-on overlay.</summary>
public enum MiniDisplay
{
    Strip,
    Overlay
}

/// <summary>What a mini display shows for one provider: nothing, its main account (no id) or an additional account.</summary>
public readonly record struct MiniDisplayChoice(bool Shown, string? AccountId)
{
    public static MiniDisplayChoice Main => new(true, null);

    public static MiniDisplayChoice None => new(false, null);

    public static MiniDisplayChoice Account(string? accountId) => new(true, accountId);
}
