using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// Provider logos as vector geometry (path data in <see cref="ProviderLogoPaths"/>).
/// </summary>
internal static class ProviderIcons
{

    /// <summary>
    /// Gets the logo geometry for a provider (a plain circle for unknown providers).
    /// </summary>
    public static Geometry GetGeometry(string provider)
    {
        var path = ProviderLogoPaths.Get(BaseProvider(provider));

        try
        {
            return (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), path);
        }
        catch
        {
            return (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), ProviderLogoPaths.Default);
        }
    }

    /// <summary>
    /// Gets the display name for a provider.
    /// </summary>
    public static string GetDisplayName(string provider)
    {
        provider = BaseProvider(provider);
        return provider == DeepSeekReadings.Id ? "DeepSeek" : provider.Length == 0 ? "?" : char.ToUpperInvariant(provider[0]) + provider[1..];
    }

    /// <summary>The display name with the account label of an additional account: "Gemini · Work".</summary>
    public static string GetDisplayName(UsageData data) => WithAccount(GetDisplayName(data.Provider), data.AccountLabel);

    /// <summary>Appends an additional account's label to a provider name; the main account (no label) keeps the name.</summary>
    public static string WithAccount(string name, string? accountLabel) =>
        string.IsNullOrWhiteSpace(accountLabel) ? name : $"{name} · {accountLabel}";

    /// <summary>The provider id of an account key ("gemini:&lt;id&gt;" is "gemini"); other ids lower-cased.</summary>
    public static string BaseProvider(string provider) =>
        AccountKey.IsAdditional(provider) ? AccountKey.Provider(provider) : DeepSeekReadings.IsDeepSeek(provider) ? DeepSeekReadings.Id : provider.ToLowerInvariant();
}
