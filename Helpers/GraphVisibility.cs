using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>The "show graphs" choice on the dashboard: per provider in <see cref="ProviderConfig.ShowGraphs"/>, per DeepSeek route in
/// <see cref="DeepSeekDisplaySettings.HiddenGraphs"/>.</summary>
public static class GraphVisibility
{
    public static IReadOnlyList<string> HiddenIds(AppSettings settings) =>
        [.. HiddenIds(settings.Providers), .. settings.DeepSeek.HiddenGraphs.Select(DeepSeekReadings.Key)];

    /// <summary>Sets the choice for one card; false when the card is unknown or the value is already that.</summary>
    public static bool TrySet(AppSettings settings, string id, bool visible)
    {
        if (!DeepSeekReadings.IsRoute(id)) return TrySet(settings.Providers, id, visible);
        var hidden = settings.DeepSeek.HiddenGraphs;
        var route = Enum.GetValues<DeepSeekRoute>().First(r => string.Equals(DeepSeekReadings.Key(r), id, StringComparison.OrdinalIgnoreCase));
        if (hidden.Contains(route) != visible) return false;
        if (visible) hidden.Remove(route); else hidden.Add(route);
        return true;
    }

    /// <summary>Ids of the providers whose graphs are switched off.</summary>
    public static IReadOnlyList<string> HiddenIds(IEnumerable<ProviderConfig>? providers) =>
        providers?.Where(p => p != null).SelectMany(p =>
            (p.ShowGraphs ? [] : new[] { p.Id }).Concat(
                (p.AdditionalAccounts ?? []).Where(a => AccountKey.SupportsAccounts(p.Id) && a is { ShowGraphs: false } && AccountKey.ValidId(a.Id))
                    .Select(a => AccountKey.For(p.Id, a))))
            .ToList() ?? [];

    /// <summary>Sets one provider's choice; false when the provider is unknown or the value is already that.</summary>
    public static bool TrySet(IEnumerable<ProviderConfig>? providers, string providerId, bool visible)
    {
        if (AccountKey.IsAdditional(providerId)) return TrySetAccount(providers, providerId, visible);
        var provider = providers?.FirstOrDefault(p => p != null && string.Equals(p.Id, providerId, StringComparison.OrdinalIgnoreCase));
        if (provider == null || provider.ShowGraphs == visible) return false;
        provider.ShowGraphs = visible;
        return true;
    }

    private static bool TrySetAccount(IEnumerable<ProviderConfig>? providers, string key, bool visible)
    {
        var provider = AccountKey.Provider(key);
        var accounts = providers?.FirstOrDefault(p => p?.Id == provider)?.AdditionalAccounts;
        if (accounts == null) return false;
        var index = accounts.FindIndex(a => a != null && AccountKey.ValidId(a.Id) &&
            string.Equals(AccountKey.For(provider, a), key, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || accounts[index].ShowGraphs == visible) return false;
        accounts[index] = accounts[index] with { ShowGraphs = visible };
        return true;
    }
}
