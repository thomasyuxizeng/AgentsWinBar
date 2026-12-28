using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AgentsWinBar.Controls;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AgentsWinBar.Views;

/// <summary>
/// One provider card on the flyout. A refresh replaces the provider's data in the view model; the slot stays, so the card
/// updates in place instead of being recreated.
/// </summary>
public sealed class ProviderSlot : InPlaceRow
{
    public string Provider { get; set; } = string.Empty;
    public UsageData? Data { get; set; }

    protected override int UpdateFromCore(InPlaceRow next)
    {
        var other = (ProviderSlot)next;
        var changed = 0;
        if (!string.Equals(Provider, other.Provider, StringComparison.Ordinal))
        {
            Provider = other.Provider;
            changed++;
            RaisePropertyChanged(nameof(Provider));
        }
        if (!EqualityComparer<UsageData?>.Default.Equals(Data, other.Data))
        {
            Data = other.Data;
            changed++;
            RaisePropertyChanged(nameof(Data));
        }
        return changed;
    }
}

/// <summary>
/// Main page displaying provider usage data.
/// </summary>
public sealed partial class MainPage : Page
{
    public event EventHandler? SettingsRequested;
    public event EventHandler? DashboardRequested;
    public event EventHandler<UsageData>? ProviderDetailRequested;

    public MainViewModel ViewModel { get; }

    /// <summary>The cards shown: one slot per provider in the view model, in its order.</summary>
    public ObservableCollection<ProviderSlot> Slots { get; } = [];

    private volatile bool _isFlyoutVisible;
    private int _slotsDirty;
    private int _uiDirty;
    private readonly CoalescedAction _syncSlots;
    private readonly CoalescedAction _updateUI;

    public MainPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<MainViewModel>();
        _syncSlots = new(run => DispatcherQueue.TryEnqueue(() => run()), SyncSlots);
        _updateUI = new(run => DispatcherQueue.TryEnqueue(() => run()), UpdateUI);
    }

    internal void SetFlyoutVisible(bool visible)
    {
        _isFlyoutVisible = visible;
        if (!visible) return;
        ViewModel.UpdateLastUpdatedText();
        LastUpdatedText.Text = ViewModel.LastUpdatedText;
        // Its times count down, and a block or a window can have ended while the flyout was closed
        UpdateDeepSeek();
        if (Interlocked.Exchange(ref _slotsDirty, 0) != 0) SyncSlots();
        if (Interlocked.Exchange(ref _uiDirty, 0) != 0) UpdateUI();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Providers.CollectionChanged += OnProvidersChanged;
        Interlocked.Exchange(ref _slotsDirty, 0);
        Interlocked.Exchange(ref _uiDirty, 0);
        SyncSlots();
        UpdateDeepSeek();
        UpdateUI();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Providers.CollectionChanged -= OnProvidersChanged;
    }

    private void OnProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_isFlyoutVisible)
        {
            Volatile.Write(ref _slotsDirty, 1);
            return;
        }
        _syncSlots.Request();
    }

    private void SyncSlots()
    {
        try
        {
            // Every account of every provider, main accounts first ("Gemini", then "Gemini · Work")
            var providers = ViewModel.AccountReadings.Select(a => a.Reading).ToList();
            InPlaceRow.Apply(Slots, providers.Select(p => new ProviderSlot { Provider = p.Provider, Data = p }).ToList(),
                slot => slot.Provider);
            UpdateEmpty();
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<MainPage>>().LogError(ex, "Updating the provider cards failed");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // An additional account's reading changes without touching Providers
        if (e.PropertyName == nameof(MainViewModel.AccountReadings))
        {
            OnProvidersChanged(sender, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.DeepSeekFlyout) && _isFlyoutVisible)
        {
            UpdateDeepSeek();
            return;
        }
        if (e.PropertyName is nameof(MainViewModel.StripReadings) or nameof(MainViewModel.OverlayReadings)) return;
        if (!_isFlyoutVisible)
        {
            Volatile.Write(ref _uiDirty, 1);
            return;
        }
        _updateUI.Request();
    }

    private void UpdateUI()
    {
        // Update error panel
        if (!string.IsNullOrEmpty(ViewModel.ErrorMessage) && ViewModel.Providers.Count == 0)
        {
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorMessageText.Text = ViewModel.ErrorMessage;
        }
        else
        {
            ErrorPanel.Visibility = Visibility.Collapsed;
        }

        UpdateEmpty();

        // Update last updated text
        LastUpdatedText.Text = ViewModel.LastUpdatedText;
    }

    private void UpdateDeepSeek()
    {
        try
        {
            DeepSeek.Update(ViewModel.DeepSeekFlyout);
            // The gap between the provider cards, only when there are any above
            DeepSeek.Margin = new Thickness(0, Slots.Count > 0 ? 8 : 0, 0, 0);
            UpdateEmpty();
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<MainPage>>().LogError(ex, "Updating the DeepSeek card failed");
        }
    }

    private void OnDeepSeekClicked(object? sender, EventArgs e) => DashboardRequested?.Invoke(this, EventArgs.Empty);

    private void UpdateEmpty() =>
        EmptyPanel.Visibility = Slots.Count == 0 && !DeepSeek.HasRows && !ViewModel.IsLoading && ErrorPanel.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Raised after layout when the cards' total height changed (a card added, removed, or grown by new data).</summary>
    internal event EventHandler? CardsHeightChanged;

    /// <summary>True once the cards have been laid out with content (before that their height says nothing).</summary>
    internal bool CardsMeasured => Cards.ActualHeight > 0;

    /// <summary>
    /// The page height in DIPs that shows every card without scrolling: the cards at their natural height (the scroll
    /// viewer measures them unconstrained), the margin around them, and the footer.
    /// </summary>
    internal double FullHeight() =>
        Cards.Margin.Top + Cards.ActualHeight + Cards.Margin.Bottom + Footer.ActualHeight;

    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height != e.PreviousSize.Height) CardsHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnProviderCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ProviderCard card)
        {
            // Remove existing handler to avoid duplicates, then add
            card.DetailRequested -= OnProviderDetailRequested;
            card.DetailRequested += OnProviderDetailRequested;
        }
    }

    private void OnProviderDetailRequested(object? sender, UsageData data)
    {
        ProviderDetailRequested?.Invoke(this, data);
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.RefreshCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            var logger = App.Services.GetRequiredService<ILogger<MainPage>>();
            logger.LogError(ex, "OnRefreshClicked failed");
        }
    }

    private void OnDashboardClicked(object sender, RoutedEventArgs e)
    {
        DashboardRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }
}
