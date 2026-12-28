using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using Microsoft.Extensions.Logging;

namespace AgentsWinBar.ViewModels;

/// <summary>
/// ViewModel for the settings page.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly ILogger<SettingsViewModel> _logger;

    [ObservableProperty]
    private ObservableCollection<ProviderConfigViewModel> _providers = [];

    [ObservableProperty]
    private int _refreshInterval;

    /// <summary>"Refresh faster while a tool is in use".</summary>
    [ObservableProperty]
    private bool _activityRefresh = true;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _startMinimized;

    [ObservableProperty]
    private bool _alwaysOnOverlay;

    [ObservableProperty]
    private bool _taskbarDisplay;

    /// <summary>Where the taskbar strip sits: "auto", "left" or "right" (see <see cref="TaskbarDisplayPositions"/>).</summary>
    [ObservableProperty]
    private string _taskbarDisplayPosition = TaskbarDisplayPositions.Auto;

    [ObservableProperty]
    private bool _alertsEnabled;

    [ObservableProperty]
    private bool _showCostTotals;

    [ObservableProperty]
    private bool _classicProviderLogos;

    [ObservableProperty]
    private decimal _apiCreditsMonthlyUsd = 200;

    [ObservableProperty]
    private int _apiCreditsCycleStartDay = 1;

    /// <summary>A copy to edit: the live settings only change on Save.</summary>
    public DeepSeekDisplaySettings DeepSeek { get; private set; } = new();

    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private ResetAnimationMode _selectedResetAnimationMode = ResetAnimationMode.WhenNotBatterySaver;

    public IReadOnlyList<ResetAnimationOption> ResetAnimationOptions { get; } =
    [
        new(ResetAnimationMode.Always, "Always on"),
        new(ResetAnimationMode.Never, "Always off"),
        new(ResetAnimationMode.WhenNotBatterySaver, "Off in battery saver")
    ];

    public string ResetAnimationDescription => "Always on / Always off / Off in battery saver";

    [ObservableProperty]
    private bool _developerModeEnabled;

    public event EventHandler? SaveRequested;
    public event EventHandler? CancelRequested;

    public SettingsViewModel(ISettingsService settingsService, ILogger<SettingsViewModel> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
    }

    /// <summary>
    /// Loads settings into the view model.
    /// </summary>
    public void Load()
    {
        var settings = _settingsService.Settings;

        Providers.Clear();
        var orderedProviders = settings.Providers.OrderBy(p => p.Order).ToList();
        for (var i = 0; i < orderedProviders.Count; i++)
        {
            var provider = orderedProviders[i];
            Providers.Add(new ProviderConfigViewModel
            {
                Id = provider.Id,
                DisplayName = provider.DisplayName,
                IsEnabled = provider.IsEnabled,
                ShowGraphs = provider.ShowGraphs,
                AdditionalAccounts = new(provider.AdditionalAccounts),
                StripChoice = provider.GetMiniDisplay(MiniDisplay.Strip),
                OverlayChoice = provider.GetMiniDisplay(MiniDisplay.Overlay),
                Order = i
            });
        }

        RefreshInterval = settings.RefreshIntervalSeconds;
        ActivityRefresh = settings.ActivityRefreshEnabled;
        StartWithWindows = settings.StartWithWindows;
        StartMinimized = settings.StartMinimized;
        AlwaysOnOverlay = settings.AlwaysOnOverlayEnabled;
        TaskbarDisplay = settings.TaskbarDisplayEnabled;
        TaskbarDisplayPosition = TaskbarDisplayPositions.Normalize(settings.TaskbarDisplayPosition);
        AlertsEnabled = settings.AlertsEnabled;
        ShowCostTotals = settings.ShowCostTotals;
        ClassicProviderLogos = settings.ClassicProviderLogos;
        ApiCreditsMonthlyUsd = settings.ApiCreditsMonthlyUsd;
        ApiCreditsCycleStartDay = settings.ApiCreditsCycleStartDay;
        DeepSeek = settings.DeepSeek.Copy();
        SelectedThemeIndex = (int)settings.Theme;
        SelectedResetAnimationMode = settings.ResetAnimationMode;
        DeveloperModeEnabled = settings.DeveloperModeEnabled;
    }

    [RelayCommand]
    private void MoveUp(ProviderConfigViewModel provider)
    {
        var index = Providers.IndexOf(provider);
        if (index <= 0) return;

        Providers.Move(index, index - 1);
        UpdateProviderOrders();
    }

    [RelayCommand]
    private void MoveDown(ProviderConfigViewModel provider)
    {
        var index = Providers.IndexOf(provider);
        if (index < 0 || index >= Providers.Count - 1) return;

        Providers.Move(index, index + 1);
        UpdateProviderOrders();
    }

    private void UpdateProviderOrders()
    {
        for (var i = 0; i < Providers.Count; i++)
        {
            Providers[i].Order = i;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        _logger.LogInformation("Saving settings...");

        var settings = _settingsService.Settings;
        var previousProviders = settings.Providers.Select(p => p with { }).ToList();
        var previous = (settings.RefreshIntervalSeconds, settings.StartWithWindows, settings.StartMinimized,
            settings.AlwaysOnOverlayEnabled, settings.TaskbarDisplayEnabled, settings.AlertsEnabled,
            settings.ShowCostTotals, settings.Theme, settings.DeveloperModeEnabled, settings.ResetAnimationMode,
            settings.ApiCreditsMonthlyUsd, settings.ApiCreditsCycleStartDay);
        var previousTaskbarPosition = settings.TaskbarDisplayPosition;
        var previousActivityRefresh = settings.ActivityRefreshEnabled;
        var previousClassicLogos = settings.ClassicProviderLogos;
        var previousDeepSeek = settings.DeepSeek;

        // Update providers (including order)
        foreach (var provider in Providers)
        {
            var existing = settings.Providers.FirstOrDefault(p => p.Id == provider.Id);
            if (existing != null)
            {
                existing.IsEnabled = provider.IsEnabled;
                existing.ShowGraphs = provider.ShowGraphs;
                existing.AdditionalAccounts = [.. provider.AdditionalAccounts];
                existing.SetMiniDisplay(MiniDisplay.Strip, provider.StripChoice);
                existing.SetMiniDisplay(MiniDisplay.Overlay, provider.OverlayChoice);
                existing.NormalizeAccounts();
                existing.Order = provider.Order;
            }
        }

        settings.RefreshIntervalSeconds = RefreshInterval;
        settings.ActivityRefreshEnabled = ActivityRefresh;
        settings.StartWithWindows = StartWithWindows;
        settings.StartMinimized = StartMinimized;
        settings.AlwaysOnOverlayEnabled = AlwaysOnOverlay;
        settings.TaskbarDisplayEnabled = TaskbarDisplay;
        settings.TaskbarDisplayPosition = TaskbarDisplayPositions.Normalize(TaskbarDisplayPosition);
        settings.AlertsEnabled = AlertsEnabled;
        settings.ShowCostTotals = ShowCostTotals;
        settings.ClassicProviderLogos = ClassicProviderLogos;
        settings.ApiCreditsMonthlyUsd = Helpers.ApiCreditsCalculator.NormalizeMonthlyUsd(ApiCreditsMonthlyUsd);
        settings.ApiCreditsCycleStartDay = ApiCreditsCycleStartDay is >= 1 and <= 28 ? ApiCreditsCycleStartDay : 1;
        settings.DeepSeek = DeepSeek.Copy();
        // Chosen on the dashboard, possibly since Settings was opened
        settings.DeepSeek.HiddenGraphs = previousDeepSeek.HiddenGraphs;
        settings.Theme = (AppTheme)SelectedThemeIndex;
        settings.ResetAnimationMode = Enum.IsDefined(SelectedResetAnimationMode)
            ? SelectedResetAnimationMode : ResetAnimationMode.WhenNotBatterySaver;
        settings.DeveloperModeEnabled = DeveloperModeEnabled;

        try { await _settingsService.SaveAsync(); }
        catch
        {
            // A failed save must not leave uncommitted edits active after the user cancels.
            settings.Providers = previousProviders;
            (settings.RefreshIntervalSeconds, settings.StartWithWindows, settings.StartMinimized,
                settings.AlwaysOnOverlayEnabled, settings.TaskbarDisplayEnabled, settings.AlertsEnabled,
                settings.ShowCostTotals, settings.Theme, settings.DeveloperModeEnabled, settings.ResetAnimationMode,
                settings.ApiCreditsMonthlyUsd, settings.ApiCreditsCycleStartDay) = previous;
            settings.TaskbarDisplayPosition = previousTaskbarPosition;
            settings.ActivityRefreshEnabled = previousActivityRefresh;
            settings.ClassicProviderLogos = previousClassicLogos;
            settings.DeepSeek = previousDeepSeek;
            throw;
        }

        // Update startup with Windows
        await UpdateStartupAsync();

        SaveRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task UpdateStartupAsync()
    {
#if WINDOWS
        try
        {
            var startupTask = await Windows.ApplicationModel.StartupTask.GetAsync("AgentsWinBarStartup");

            if (StartWithWindows)
            {
                await startupTask.RequestEnableAsync();
            }
            else
            {
                startupTask.Disable();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update startup setting");
        }
#else
        await Task.CompletedTask;
#endif
    }
}

public sealed record ResetAnimationOption(ResetAnimationMode Mode, string DisplayName);

/// <summary>
/// ViewModel for a provider configuration item.
/// </summary>
public partial class ProviderConfigViewModel : ObservableObject
{
    public ObservableCollection<ProviderAccount> AdditionalAccounts { get; init; } = [];

    /// <summary>What the taskbar strip shows for this provider.</summary>
    [ObservableProperty]
    private MiniDisplayChoice _stripChoice = MiniDisplayChoice.Main;

    /// <summary>What the overlay shows for this provider.</summary>
    [ObservableProperty]
    private MiniDisplayChoice _overlayChoice = MiniDisplayChoice.Main;

    public MiniDisplayChoice GetChoice(MiniDisplay display) => display == MiniDisplay.Strip ? StripChoice : OverlayChoice;

    public void SetChoice(MiniDisplay display, MiniDisplayChoice choice)
    {
        if (display == MiniDisplay.Strip) StripChoice = choice;
        else OverlayChoice = choice;
    }

    public ProviderAccount AddAccount(string label, string home)
    {
        if (!AccountKey.SupportsAccounts(ProviderConstants.ValidateAndNormalize(Id))) throw new NotSupportedException();
        if (!Path.IsPathFullyQualified(home)) throw new ArgumentException("Expected an absolute account home.");
        var account = new ProviderAccount(Guid.NewGuid().ToString("N"), label.Trim(),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)));
        if (!account.IsValid || AdditionalAccounts.Any(a => a.Home.Equals(account.Home, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Invalid label or duplicate account home.");
        AdditionalAccounts.Add(account);
        return account;
    }

    public void SetAccountGraphs(ProviderAccount account, bool visible)
    {
        var index = AdditionalAccounts.IndexOf(account);
        if (index >= 0 && account.ShowGraphs != visible)
            AdditionalAccounts[index] = account with { ShowGraphs = visible };
    }

    public void RemoveAccount(ProviderAccount account)
    {
        if (!AdditionalAccounts.Remove(account)) return;
        // A display that showed the removed account shows the main account instead
        if (StripChoice.AccountId == account.Id) StripChoice = MiniDisplayChoice.Main;
        if (OverlayChoice.AccountId == account.Id) OverlayChoice = MiniDisplayChoice.Main;
    }

    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _showGraphs = true;

    [ObservableProperty]
    private int _order;

    public string IconPath => GetProviderIconPath(Id);

    private static string GetProviderIconPath(string providerId) => Helpers.ProviderLogoPaths.Get(providerId);
}
