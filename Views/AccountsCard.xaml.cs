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
    private bool _loadingAccounts;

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
            ? "Add the folder set in CLAUDE_CONFIG_DIR for each sign-in. Claude Code handles renewal. The flyout and dashboard show every account."
            : "Add an agy home folder for each Antigravity sign-in. The flyout and dashboard show every account.";
        AccountHomeBox.Header = claude ? "Claude Code config folder" : "agy home folder";
        AccountHomeBox.PlaceholderText = "Full folder path";
        CompactHint.Text = $"The compact widgets have room for one {name} account";
        LoadCompactAccountChoices();
    }

    /// <summary>"Main account" plus every additional account; the saved choice selected (main when it is gone).</summary>
    private void LoadCompactAccountChoices()
    {
        if (_provider is not { } provider) return;
        _loadingAccounts = true;
        try
        {
            CompactAccountComboBox.Items.Clear();
            var main = new ComboBoxItem { Content = "Main account", Tag = null };
            CompactAccountComboBox.Items.Add(main);
            CompactAccountComboBox.SelectedItem = main;
            foreach (var account in provider.AdditionalAccounts)
            {
                var item = new ComboBoxItem { Content = account.Label, Tag = account.Id };
                CompactAccountComboBox.Items.Add(item);
                if (account.Id == provider.CompactAccountId) CompactAccountComboBox.SelectedItem = item;
            }
            CompactAccountComboBox.IsEnabled = provider.AdditionalAccounts.Count > 0;
        }
        finally { _loadingAccounts = false; }
    }

    private void OnCompactAccountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAccounts || _provider is not { } provider) return;
        provider.CompactAccountId = (CompactAccountComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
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
                LoadCompactAccountChoices();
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
        {
            provider.RemoveAccount(account);
            LoadCompactAccountChoices();
        }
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
