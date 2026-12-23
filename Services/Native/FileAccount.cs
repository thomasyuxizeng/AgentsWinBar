using AgentsWinBar.Models;

namespace AgentsWinBar.Services.Native;

/// <summary>An additional sign-in together with its provider. Account ids are local to the provider.</summary>
public sealed record FileAccount(string Provider, ProviderAccount Account)
{
    internal string Key => AccountKey.For(Provider, Account);
    internal string CredentialPath => PathFor(Provider, Account.Home);

    internal static string PathFor(string provider, string home) => provider switch
    {
        "claude" => Path.Combine(home, ".credentials.json"), // CLAUDE_CONFIG_DIR itself
        "gemini" => FileAntigravityCredentialSource.PathFor(home),
        _ => throw new NotSupportedException()
    };

    internal static IEnumerable<FileAccount> Enabled(AppSettings settings, string? provider = null) =>
        settings.DeveloperModeEnabled ? [] : settings.Providers
            .Where(p => p.IsEnabled && AccountKey.SupportsAccounts(p.Id) && (provider == null || p.Id == provider))
            .SelectMany(p => (p.AdditionalAccounts ?? []).Where(a => a is { IsValid: true }).Select(a => new FileAccount(p.Id, a)));
}
