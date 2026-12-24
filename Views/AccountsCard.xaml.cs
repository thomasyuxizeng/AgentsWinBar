using AgentsWinBar.Models;
using AgentsWinBar.Services.Native;
using AgentsWinBar.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Views;

/// <summary>Additional sign-ins for one provider. Changes stay on the view model until Settings is saved.</summary>
public sealed partial class AccountsCard : UserControl
{
    private ProviderConfigViewModel? _provider;

    public AccountsCard() => InitializeComponent();

    internal void SetProvider(ProviderConfigViewModel? provider)
    {
        _provider = provider;
        Visibility = provider != null ? Visibility.Visible : Visibility.Collapsed;
        AccountsItemsControl.ItemsSource = provider?.AdditionalAccounts;
        AccountErrorText.Visibility = Visibility.Collapsed;
        if (provider == null) return;

        var claude = provider.Id == "claude";
        var name = Helpers.ProviderIcons.GetDisplayName(provider.Id);
        Heading.Text = $"{name} accounts";
        Description.Text = claude
            ? "Add the folder set in CLAUDE_CONFIG_DIR for each sign-in. Claude Code handles renewal. The flyout and dashboard show every account; pick the one the taskbar strip and overlay show below."
            : "Add an agy home folder for each Antigravity sign-in. The flyout and dashboard show every account; pick the one the taskbar strip and overlay show below.";
        AccountHomeBox.Header = claude ? "Claude Code config folder" : "agy home folder";
        AccountHomeBox.PlaceholderText = "Full folder path";
    }

    private void OnAddAccountClicked(object sender, RoutedEventArgs e)
    {
        if (_provider is not { } provider) return;
        var label = AccountLabelBox.Text.Trim();
        var home = AccountHomeBox.Text.Trim().Trim('"');
        string? error = null;
        if (label.Length == 0) error = "Give the account a label.";
        else if (label.Contains('@')) error = "Use a label, not an email address.";
        else if (!Path.IsPathFullyQualified(home)) error = "Enter the full path to the account folder.";
        else if (!File.Exists(FileAccount.PathFor(provider.Id, home)))
            error = provider.Id == "claude"
                ? "No .credentials.json in that folder. Sign in to Claude Code with CLAUDE_CONFIG_DIR set to this folder first."
                : "No agy sign-in in that folder. Sign in with agy using that folder as its home first.";
        if (error == null)
        {
            try
            {
                provider.AddAccount(label, home);
                AccountLabelBox.Text = string.Empty;
                AccountHomeBox.Text = string.Empty;
            }
            catch (ArgumentException) { error = "That folder is already added, or the label is not allowed."; }
        }
        AccountErrorText.Text = error ?? string.Empty;
        AccountErrorText.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAccountGraphsClicked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: ProviderAccount account } check)
            _provider?.SetAccountGraphs(account, check.IsChecked == true);
    }

    private void OnRemoveAccountClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ProviderAccount account } && _provider is { } provider)
            provider.RemoveAccount(account);
    }

    private async void OnBrowseAccountHomeClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var window = App.Windows.OfType<SettingsWindow>().FirstOrDefault();
            if (window == null) return;
            var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var folder = await picker.PickSingleFolderAsync();
            if (folder != null) AccountHomeBox.Text = folder.Path;
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<AccountsCard>>().LogWarning("Folder picker failed ({Type})", ex.GetType().Name);
        }
    }
}
