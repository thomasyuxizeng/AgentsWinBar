using System.Globalization;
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

    /// <summary>
    /// The mark on a provider's logo while a mini display shows an additional account, for each of one provider's accounts by id, so it
    /// cannot be taken for the main one or for another: the label's initial ("Work" is "W"). Accounts that share an initial get the
    /// first later character that sets each apart as well ("Uni" and "Uno" are "Ui" and "Uo"), or their number when none does.
    /// </summary>
    public static IReadOnlyDictionary<string, string> AccountMarks(IEnumerable<(string Id, string Label)> accounts)
    {
        var marks = new Dictionary<string, string>();
        var labels = accounts.Select(a => (a.Id, Letters: Letters(a.Label))).ToList();
        foreach (var group in labels.GroupBy(a => a.Letters.FirstOrDefault() ?? string.Empty))
        {
            var members = group.ToList();
            for (var i = 0; i < members.Count; i++)
            {
                var (id, letters) = members[i];
                var others = members.Where((_, n) => n != i).Select(m => m.Letters).ToList();
                marks[id] = group.Key.Length == 0 || others.Count == 0 ? group.Key : group.Key + Apart(letters, others, i);
            }
        }
        return marks;

        static string[] Letters(string? label)
        {
            var text = (label ?? string.Empty).Trim().ToUpperInvariant();
            return StringInfo.ParseCombiningCharacters(text).Select(at => StringInfo.GetNextTextElement(text, at)).ToArray();
        }

        static string Apart(string[] letters, List<string[]> others, int index)
        {
            for (var at = 1; at < letters.Length; at++)
                if (!string.IsNullOrWhiteSpace(letters[at]) && others.All(o => o.Length <= at || o[at] != letters[at])) return letters[at].ToLowerInvariant();
            return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>More than one visible character ("Ui"), counting an emoji as one.</summary>
    public static bool IsLongMark(string mark) => new StringInfo(mark).LengthInTextElements > 1;

    /// <summary>Whether <paramref name="display"/> has something to show: an enabled provider not set to None, or a DeepSeek route.</summary>
    public static bool HasContent(AppSettings settings, MiniDisplay display) =>
        settings.DeepSeek.Routes(DeepSeekDisplaySettings.PlaceOf(display)).Count > 0 ||
        settings.Providers.Any(p => p.IsEnabled && p.GetMiniDisplay(display).Shown);
}
