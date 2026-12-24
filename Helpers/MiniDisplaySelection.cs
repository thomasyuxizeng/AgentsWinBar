using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>Which account readings the taskbar strip and the overlay show: at most one per provider, as chosen in Settings.</summary>
public static class MiniDisplaySelection
{
    /// <summary>
    /// One reading per provider for <paramref name="display"/>, in the order given: the chosen additional account, the main
    /// account when nothing or a missing account is chosen, and none for a provider set to None. Each provider's main
    /// reading must come first in its group; a provider without settings shows its main account.
    /// </summary>
    public static IReadOnlyList<T> Pick<T>(IEnumerable<T> readings, Func<T, string> providerOf, Func<T, string?> accountIdOf,
        IEnumerable<ProviderConfig> providers, MiniDisplay display) where T : class
    {
        var configs = providers.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        return readings.GroupBy(providerOf, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var choice = configs.GetValueOrDefault(group.Key)?.GetMiniDisplay(display) ?? MiniDisplayChoice.Main;
                if (!choice.Shown) return null;
                return group.FirstOrDefault(a => choice.AccountId != null && accountIdOf(a) == choice.AccountId) ?? group.First();
            })
            .OfType<T>()
            .ToList();
    }

    /// <summary>Whether <paramref name="display"/> has a provider to show: an enabled provider not set to None.</summary>
    public static bool HasContent(AppSettings settings, MiniDisplay display) =>
        settings.Providers.Any(p => p.IsEnabled && p.GetMiniDisplay(display).Shown);
}
