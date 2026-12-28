using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Extensions.DependencyInjection;

namespace AgentsWinBar.Views;

/// <summary>
/// Detail page for a provider's usage data.
/// </summary>
public sealed partial class ProviderDetailPage : Page
{
    private UsageData? _data;
    private readonly Helpers.CoalescedAction _followReading;
    private ViewModels.MainViewModel? _viewModel;
    private Services.UsageHistoryStore? _history;
    private readonly Dictionary<string, Controls.WindowCard> _cards = new(StringComparer.Ordinal);
    private string _cardsShown = string.Empty;

    public event EventHandler? BackRequested;

    public ProviderDetailPage()
    {
        InitializeComponent();
        _followReading = new(run => DispatcherQueue.TryEnqueue(() => run()), FollowReading);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is UsageData data)
        {
            _data = data;
            _viewModel = App.Services.GetRequiredService<ViewModels.MainViewModel>();
            _history = App.Services.GetRequiredService<Services.UsageHistoryStore>();
            _viewModel.Providers.CollectionChanged += OnProvidersChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateUI();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.Providers.CollectionChanged -= OnProvidersChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
        WindowsHost.Children.Clear();
        foreach (var card in _cards.Values) card.Cleanup();
        Limits.Cleanup();
        _cards.Clear();
        _cardsShown = string.Empty;
        base.OnNavigatedFrom(e);
    }

    private void OnProvidersChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => _followReading.Request();

    private void FollowReading()
    {
        if (!ReferenceEquals(Frame?.Content, this)) return;   // left the page before its turn came
        // Every account's reading, so a page opened for an additional account follows that account
        var latest = _viewModel?.FlyoutReadings.FirstOrDefault(a => a.Key == _data?.Provider)?.Reading;
        if (latest != null) { _data = latest; UpdateUI(); }
        else if (AccountKey.IsAdditional(_data?.Provider))
            BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ViewModels.MainViewModel.AccountReadings) or nameof(ViewModels.MainViewModel.FlyoutReadings))) return;
        _followReading.Request();
    }

    private void OnCostDaysChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CostChart != null) UpdateCost();
    }

    private void UpdateCost()
    {
        var cost = _data?.Cost;
        CostSection.Visibility = cost?.HasData == true ? Visibility.Visible : Visibility.Collapsed;
        if (cost == null) return;
        CostTotals.SetRows(Helpers.CostFormatter.CardRows(cost));
        var days = CostDaysSelector.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var n) ? n : 30;
        var today = DateOnly.FromDateTime(DateTime.Now);
        CostChart.SetSeries(Helpers.CostSeriesBuilder.Daily(cost, today, days), cost.CurrencyCode);
        CostModels.SetRows(Helpers.CostSeriesBuilder.TopModels(cost, today).Select(m =>
            (m.ModelName, m.Cost.HasValue ? Helpers.CostFormatter.ShortMoney(m.Cost.Value, cost.CurrencyCode) : "Unpriced", $"{Helpers.CostFormatter.Tokens(m.TotalTokens)} tokens")).ToList());
        var stale = cost.IsStale ? Helpers.StaleCaption.Old(cost.LastSuccessfulFetch, DateTime.UtcNow) : string.Empty;
        SetLine(CostStaleText, stale);
        CostStaleRow.Visibility = CostStaleText.Visibility;
        ToolTipService.SetToolTip(CostStaleRow, stale.Length > 0 ? Helpers.StaleCaption.CostText(true, cost.LastSuccessfulFetch, DateTime.UtcNow) : null);
        ToolTipService.SetToolTip(CostTotals, $"{Helpers.CostFormatter.Summary(cost)}\nEstimated from the logs on this PC. Not your bill.\nRead: {DashboardFormat.Local(cost.FetchedAt)}" +
            (cost.Coverage.Unpriced > 0 || cost.Coverage.Unmetered > 0 ? "\nSome models or sessions have no known price or token count." : string.Empty));
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private string EarlyDetailFor(IReadOnlyList<Helpers.EarlyReset> resets, string windowKey)
    {
        var reset = resets.Where(r => string.Equals(r.Provider, _data?.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.WindowKey, windowKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.DetectedAtUtc).FirstOrDefault();
        return reset == null ? string.Empty
            : Helpers.EarlyResetDisplay.Detail(reset.DetectedAtUtc, reset.PreviousPercent, reset.CurrentPercent, DateTime.UtcNow);
    }

    /// <summary>One card a window, those of the pool shared by Claude and GPT models under their own heading. Cards are kept between readings.</summary>
    private void ShowWindows(UsageData data, DateTime now)
    {
        var earlyResets = App.Services.GetService<Services.IEarlyResetStore>()?.GetActive(now) ?? [];
        var oldReading = Helpers.UsageStaleness.OldReadingUtc(data);
        List<(string Key, string Title, UsageWindow Window, WindowLock? Lock)> windows = [];
        if (data.Session != null) windows.Add(("session", data.SessionLabel, data.Session, Helpers.WindowLocks.Session(data, now)));
        if (data.Weekly != null) windows.Add(("weekly", data.WeeklyLabel, data.Weekly, null));
        if (data.Tertiary != null) windows.Add(("tertiary", data.TertiaryLabel, data.Tertiary, null));
        foreach (var extra in data.ExtraWindows)
            windows.Add((Services.UsageHistoryStore.ExtraWindowKey(extra), extra.Title, extra.Window, Helpers.WindowLocks.Extra(data, extra, now)));
        windows = windows.DistinctBy(w => w.Key).OrderBy(w => Helpers.WindowTitles.IsExternal(w.Title)).ToList();

        var shown = string.Join('\n', windows.Select(w => w.Key));
        if (shown != _cardsShown)
        {
            _cardsShown = shown;
            WindowsHost.Children.Clear();
            foreach (var stale in _cards.Keys.Where(k => windows.All(w => w.Key != k)).ToList())
                if (_cards.Remove(stale, out var card)) card.Cleanup();
            var grouped = false;
            foreach (var (key, title, _, _) in windows)
            {
                if (!grouped && Helpers.WindowTitles.IsExternal(title))
                {
                    grouped = true;
                    WindowsHost.Children.Add(new TextBlock { Text = Helpers.WindowTitles.ExternalGroup, Style = (Style)Resources["GroupHeading"] });
                }
                if (!_cards.TryGetValue(key, out var card)) _cards[key] = card = new Controls.WindowCard();
                WindowsHost.Children.Add(card);
            }
        }
        foreach (var (key, title, window, locked) in windows)
            _cards[key].Show(
                Helpers.WindowLine.For(title, window, now, EarlyDetailFor(earlyResets, key), oldReadingUtc: oldReading, locked: locked) with { Title = Helpers.WindowTitles.InGroup(title) }, window,
                window.NoMeter ? null : Helpers.BurndownBuilder.Build(_history?.Get(data.Provider, Services.UsageHistoryStore.WindowKey(key, window)) ?? [], window, now, forecast: oldReading == null));
        DashboardFormat.SetVisible(LimitsSection, windows.Count > 0 && Limits.Show(data.SpendLimit, data.BankedResets, now, oldReading));
        LimitsSection.Opacity = WindowsHost.Opacity = oldReading != null ? DashboardFormat.OldNumbersOpacity : 1;
        DashboardFormat.SetVisible(WindowsHost, windows.Count > 0);
        AgeText.Set(oldReading is { } read ? new(Helpers.StateEmphasis.Caution, Helpers.StaleCaption.Old(read, now)) : null);
    }

    /// <summary>What is wrong, one row each: no sign-in, a failed refresh (unless that is why), an incident at the provider.</summary>
    private void ShowNotices(UsageData data, DateTime now)
    {
        var name = Helpers.ProviderIcons.GetDisplayName(data.Provider);
        var signedOut = Helpers.UsageStaleness.IsSignedOut(data);
        if (signedOut)
            SignedOutNotice.Show("Signed out", string.Empty, SignedOutHintFor(data.Provider),
                AccountKey.IsValidProvider(data.Provider) ? ("Sign in", $"Sign in to {name}") : null);
        else SignedOutNotice.Hide();
        if (data.HasError && !signedOut)
            FailedNotice.Show("Refresh failed", Helpers.RefreshFailure.Short(data.Error), data.Error, ("Retry", $"Refresh {name} again"));
        else FailedNotice.Hide();

        var status = data.ServiceStatus;
        var page = Helpers.ProviderStatusPresentation.StatusPageUri(status);
        if (Helpers.ProviderStatusPresentation.IsIncident(status))
        {
            var title = Helpers.StatusDetailCaption.BannerTitle(status);
            IncidentNotice.Show(title.Length > 0 ? title : Helpers.ProviderStatusPresentation.Description(status), Helpers.IncidentCaption.AgeText(status, now),
                Helpers.IncidentCaption.UpdateBody(status), link: page != null ? ("Status page", page) : null,
                critical: Helpers.ProviderStatusPresentation.Severity(status) == Helpers.ProviderStatusSeverity.Error, wide: true);
        }
        else IncidentNotice.Hide();

        DashboardFormat.SetVisible(ServiceRow, status != null);
        DashboardFormat.SetText(ServiceText, Helpers.ProviderStatusPresentation.Description(status));
        DashboardFormat.SetVisible(ServiceLink, page != null);
        ServiceLink.NavigateUri = page;
        ToolTipService.SetToolTip(ServiceRow, data.StatusIsStale ? Helpers.StaleCaption.StatusText(true, data.LastSuccessfulStatusFetch, now) : null);
    }

    private void UpdateUI()
    {
        if (_data == null) return;

        // Header
        ProviderIcon.Data = Helpers.ProviderIcons.GetGeometry(_data.Provider);
        ProviderName.Text = Helpers.ProviderIcons.WithAccount(FormatProviderName(Helpers.ProviderIcons.BaseProvider(_data.Provider)), _data.AccountLabel);
        UpdateCost();
        var now = DateTime.UtcNow;
        ShowNotices(_data, now);
        ShowWindows(_data, now);

        // Details
        if (!string.IsNullOrEmpty(_data.Plan))
        {
            PlanRow.Visibility = Visibility.Visible;
            PlanText.Text = Helpers.PlanNameFormatter.Display(_data.Plan);
        }
        else
        {
            PlanRow.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrEmpty(_data.Status))
        {
            StatusRow.Visibility = Visibility.Visible;
            StatusText.Text = _data.Status;
        }
        else
        {
            StatusRow.Visibility = Visibility.Collapsed;
        }

        FetchedAtText.Text = _data.UsageIsStale
            ? Helpers.StatusDetailCaption.FetchedWhenStale(DashboardFormat.Local(_data.FetchedAt), _data.FetchedAt,
                true, _data.LastSuccessfulFetch, now)
            : DashboardFormat.Local(_data.FetchedAt);

        // The failure in full, to read and copy
        DashboardFormat.SetVisible(ErrorSection, _data.HasError && !Helpers.UsageStaleness.IsSignedOut(_data));
        ErrorTextBox.Text = _data.Error ?? string.Empty;
    }

    private static string SignedOutHintFor(string provider)
    {
        var hint = AccountKey.IsValidProvider(provider) ? Helpers.AuthFailureDetector.GetSignInHint(provider) : string.Empty;
        return string.IsNullOrWhiteSpace(hint) ? "Sign in again to keep usage up to date." : hint;
    }

    private void OnSignInClicked(object? sender, EventArgs e)
    {
        if (_data != null && AccountKey.IsValidProvider(_data.Provider)) SignInAction.Start(_data.Provider);
    }

    private void OnRetryClicked(object? sender, EventArgs e) =>
        _viewModel?.RefreshCommand.ExecuteAsync(null).SafeFireAndForget(ex => App.LogHandled("Refreshing from the details failed", ex));

    private static void SetLine(TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCopyError(object sender, RoutedEventArgs e)
    {
        if (_data?.Error != null)
        {
            var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dataPackage.SetText(_data.Error);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
        }
    }


    private static string FormatProviderName(string provider) => provider.ToLowerInvariant() switch
    {
        "claude" => "Claude",
        "codex" => "Codex",
        "gemini" => "Gemini",
        "cursor" => "Cursor",
        "copilot" => "Copilot",
        Helpers.DeepSeekReadings.Id => "DeepSeek",
        _ => provider
    };
}
