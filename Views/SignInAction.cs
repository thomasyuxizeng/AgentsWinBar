using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.Services.Native;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentsWinBar.Views;

/// <summary>What every "Sign in" button does: watch for the new sign-in, then open the provider's own sign-in (for an additional account, in its own folder).</summary>
internal static class SignInAction
{
    public static void Start(string provider)
    {
        var logger = App.Services.GetRequiredService<ILogger<SignInLauncher>>();
        try
        {
            var watcher = App.Services.GetRequiredService<ISignInWatcher>();
            var launcher = App.Services.GetRequiredService<ISignInLauncher>();
            // Watch first so a sign-in the tool writes right away is not missed
            if (AccountKey.IsAdditional(provider))
            {
                var account = FileAccount.Enabled(App.Services.GetRequiredService<ISettingsService>().Settings)
                    .FirstOrDefault(a => string.Equals(a.Key, provider, StringComparison.OrdinalIgnoreCase));
                if (account == null) return;
                watcher.Begin(account);
                if (!launcher.Launch(account.Provider, account.Account.Home).Started) watcher.Cancel(account.Key);
                return;
            }
            var id = ProviderConstants.ValidateAndNormalize(provider);
            watcher.Begin(id);
            if (!launcher.Launch(id).Started) watcher.Cancel(id);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sign-in for {Provider} could not be opened", provider);
        }
    }
}
