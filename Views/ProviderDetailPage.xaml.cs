using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Extensions.DependencyInjection;

namespace AgentsWinBar.Views;

/// <summary>
/// One extra usage window on the detail page (e.g. "Claude and GPT weekly").
/// </summary>
public sealed class ExtraWindowRow
{
    public string Title { get; set; } = string.Empty;
    public Helpers.WindowAccent Accent { get; set; }
    public double Percent { get; set; }
    public double TimePercent { get; set; } = -1;
    public string PaceText { get; set; } = string.Empty;
    public string PercentText { get; set; } = string.Empty;
    public string ResetText { get; set; } = string.Empty;
    public DateTime? ResetDetectedAtUtc { get; set; }
    public double? ResetFromUsedPercent { get; set; }
    public Helpers.BurndownSeries History { get; set; } = new();
    public string EarlyDetail { get; set; } = string.Empty;
    public Visibility EarlyVisibility => string.IsNullOrEmpty(EarlyDetail) ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Detail page for a provider's usage data.
/// </summary>
public sealed partial class ProviderDetailPage : Page
{
    private UsageData? _data;
    private readonly Helpers.CoalescedAction _followReading;
    private ViewModels.MainViewModel? _viewModel;
    private Services.UsageHistoryStore? _history;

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
        base.OnNavigatedFrom(e);
    }

    private void OnProvidersChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => _followReading.Request();

    private void FollowReading()
    {
        if (!ReferenceEquals(Frame?.Content, this)) return;   // left the page before its turn came
        // Every account's reading, so a page opened for an additional account follows that account
        var latest = _viewModel?.AccountReadings.FirstOrDefault(a => a.Key == _data?.Provider)?.Reading;
        if (latest != null) { _data = latest; UpdateUI(); }
        else if (AccountKey.IsAdditional(_data?.Provider))
            BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ViewModels.MainViewModel.AccountReadings)) return;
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
        CostTotalText.Text = $"30 days: {Helpers.CostFormatter.Money(cost.Last30DaysCostUSD, cost.CurrencyCode)} · {Helpers.CostFormatter.Tokens(cost.Last30DaysTokens)} tokens";
        CostTodayText.Text = $"Today: {Helpers.CostFormatter.Money(cost.TodayCostUSD, cost.CurrencyCode)} · {Helpers.CostFormatter.Tokens(cost.TodayTokens)} tokens";
        var days = CostDaysSelector.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var n) ? n : 30;
        var today = DateOnly.FromDateTime(DateTime.Now);
        CostChart.SetSeries(Helpers.CostSeriesBuilder.Daily(cost, today, days), cost.CurrencyCode);
        CostModelsList.ItemsSource = Helpers.CostSeriesBuilder.TopModels(cost, today).Select(m =>
            $"{m.ModelName}: {(m.Cost.HasValue ? Helpers.CostFormatter.Money(m.Cost.Value, cost.CurrencyCode) : "Unpriced")} · {Helpers.CostFormatter.Tokens(m.TotalTokens)} tokens").ToList();
        CostNote.Text = $"Local logs · list-price estimates, not billing · captured {DashboardFormat.Local(cost.FetchedAt)}." +
            (cost.Coverage.Unpriced > 0 || cost.Coverage.Unmetered > 0 ? " Some models or sessions are unpriced or unmetered." : "") +
            (cost.IsStale ? " " + Helpers.StaleCaption.Text(true, cost.LastSuccessfulFetch, DateTime.UtcNow) + "." : "");
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private string EarlyDetailFor(IReadOnlyList<Helpers.EarlyReset> resets, string windowKey, double percent)
    {
        var reset = resets.Where(r => string.Equals(r.Provider, _data?.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.WindowKey, windowKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.DetectedAtUtc).FirstOrDefault();
        return reset == null ? string.Empty
            : Helpers.EarlyResetDisplay.Detail(reset.DetectedAtUtc, reset.PreviousPercent, reset.CurrentPercent, DateTime.UtcNow);
    }

    /// <summary>Shows the RESET EARLY chip and detail line for a window, or collapses both when it was not reset early.</summary>
    private void ShowEarlyReset(Border chip, TextBlock detail, IReadOnlyList<Helpers.EarlyReset> resets, string windowKey, double percent)
    {
        var text = EarlyDetailFor(resets, windowKey, percent);
        var visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        chip.Visibility = visibility;
        detail.Visibility = visibility;
        detail.Text = text;
    }

    private void UpdateUI()
    {
        if (_data == null) return;

        // Header
        ProviderIcon.Data = Helpers.ProviderIcons.GetGeometry(_data.Provider);
        ProviderName.Text = Helpers.ProviderIcons.WithAccount(FormatProviderName(Helpers.ProviderIcons.BaseProvider(_data.Provider)), _data.AccountLabel);
        UpdateCost();
        UpdateHistory(SessionHistory, "session", _data.Session);
        UpdateHistory(WeeklyHistory, "weekly", _data.Weekly);
        TertiaryHistory.Accent = Helpers.WindowAccents.FromTitle(_data.TertiaryLabel);
        UpdateHistory(TertiaryHistory, "tertiary", _data.Tertiary);

        var status = _data.ServiceStatus;
        ServiceStatusBanner.Visibility = Helpers.ProviderStatusPresentation.ShowBanner(status)
            ? Visibility.Visible : Visibility.Collapsed;
        ServiceStatusBanner.BorderBrush = Controls.ProviderStatusVisuals.Brush(status);
        var now = DateTime.UtcNow;
        var statusStale = Helpers.StaleCaption.StatusText(_data.StatusIsStale, _data.LastSuccessfulStatusFetch, now);
        ServiceStatusDescription.Text = Helpers.ProviderStatusPresentation.Description(status);

        // Incident detail under the description (nothing extra when the provider reports none)
        var incidentTitle = Helpers.StatusDetailCaption.BannerTitle(status);
        var incidentBody = Helpers.IncidentCaption.UpdateBody(status);
        var incidentAge = Helpers.IncidentCaption.AgeText(status, now);
        SetLine(ServiceStatusIncidentTitle, incidentTitle);
        SetLine(ServiceStatusIncidentBody, incidentBody);
        ToolTipService.SetToolTip(ServiceStatusIncidentBody, incidentBody.Length > 0 ? incidentBody : null);
        SetLine(ServiceStatusIncidentAge, incidentAge);

        // Stale status line sits with the status: inside the banner, or alone when the banner is hidden
        var bannerShown = ServiceStatusBanner.Visibility == Visibility.Visible;
        SetLine(ServiceStatusStale, bannerShown ? statusStale : string.Empty);
        SetLine(ServiceStatusStaleAlone, bannerShown ? string.Empty : statusStale);
        ServiceStatusLink.NavigateUri = Helpers.ProviderStatusPresentation.StatusPageUri(status);
        ServiceStatusLink.Visibility = ServiceStatusLink.NavigateUri != null ? Visibility.Visible : Visibility.Collapsed;

        // Update section titles based on provider (e.g., "Session/Weekly" for Claude/Codex, "Pro/Flash" for Gemini)
        SessionSectionTitle.Text = $"{_data.SessionLabel} usage";
        WeeklySectionTitle.Text = $"{_data.WeeklyLabel} usage";
        TertiarySectionTitle.Text = _data.TertiaryLabel;

        var earlyResets = App.Services.GetService<Services.IEarlyResetStore>()?.GetActive(DateTime.UtcNow) ?? [];

        // Session usage
        if (_data.Session != null)
        {
            SessionSection.Visibility = Visibility.Visible;
            SessionMeter.Percent = _data.Session.Percent;
            SessionMeter.TimePercent = _data.Session.ElapsedPercent ?? -1;
            SessionMeter.PaceText = _data.Session.PaceSummary;
            SessionPercentText.Text = $"{_data.Session.PercentText} used";
            SessionResetText.Text = _data.Session.ResetText;
            ShowEarlyReset(SessionEarlyChip, SessionEarlyDetail, earlyResets, "session", _data.Session.Percent);
            SessionMeter.ResetFromPercent = _data.Session.ResetFromUsedPercent;
            SessionMeter.ResetDetectedAtUtc = _data.Session.ResetDetectedAtUtc;
        }
        else
        {
            SessionSection.Visibility = Visibility.Collapsed;
        }

        // Weekly usage
        if (_data.Weekly != null)
        {
            WeeklySection.Visibility = Visibility.Visible;
            WeeklyMeter.Percent = _data.Weekly.Percent;
            WeeklyMeter.TimePercent = _data.Weekly.ElapsedPercent ?? -1;
            WeeklyMeter.PaceText = _data.Weekly.PaceSummary;
            WeeklyPercentText.Text = $"{_data.Weekly.PercentText} used";
            WeeklyResetText.Text = _data.Weekly.ResetText;
            ShowEarlyReset(WeeklyEarlyChip, WeeklyEarlyDetail, earlyResets, "weekly", _data.Weekly.Percent);
            WeeklyMeter.ResetFromPercent = _data.Weekly.ResetFromUsedPercent;
            WeeklyMeter.ResetDetectedAtUtc = _data.Weekly.ResetDetectedAtUtc;
        }
        else
        {
            WeeklySection.Visibility = Visibility.Collapsed;
        }

        // Tertiary usage (e.g., Sonnet Weekly for Claude)
        if (_data.Tertiary != null)
        {
            TertiarySection.Visibility = Visibility.Visible;
            TertiaryMeter.Percent = _data.Tertiary.Percent;
            TertiaryMeter.Accent = Helpers.WindowAccents.FromTitle(_data.TertiaryLabel);
            TertiaryMeter.TimePercent = _data.Tertiary.ElapsedPercent ?? -1;
            TertiaryMeter.PaceText = _data.Tertiary.PaceSummary;
            TertiaryPercentText.Text = $"{_data.Tertiary.PercentText} used";
            TertiaryResetText.Text = _data.Tertiary.ResetText;
            ShowEarlyReset(TertiaryEarlyChip, TertiaryEarlyDetail, earlyResets, "tertiary", _data.Tertiary.Percent);
            TertiaryMeter.ResetFromPercent = _data.Tertiary.ResetFromUsedPercent;
            TertiaryMeter.ResetDetectedAtUtc = _data.Tertiary.ResetDetectedAtUtc;
        }
        else
        {
            TertiarySection.Visibility = Visibility.Collapsed;
        }

        // Extra windows (detail page only; the always-on displays don't show these)
        ExtraWindowsList.ItemsSource = _data.ExtraWindows.Select(x => new ExtraWindowRow
        {
            Title = x.Title,
            Accent = Helpers.WindowAccents.FromTitle(x.Title),
            Percent = x.Window.Percent,
            TimePercent = x.Window.ElapsedPercent ?? -1,
            PaceText = x.Window.PaceSummary,
            PercentText = $"{x.Window.PercentText} used",
            ResetText = x.Window.ResetText,
            ResetDetectedAtUtc = x.Window.ResetDetectedAtUtc,
            ResetFromUsedPercent = x.Window.ResetFromUsedPercent,
            EarlyDetail = EarlyDetailFor(earlyResets, Services.UsageHistoryStore.ExtraWindowKey(x), x.Window.Percent),
            History = Helpers.BurndownBuilder.Build(_history?.Get(_data.Provider, Services.UsageHistoryStore.ExtraWindowKey(x)) ?? [],
                x.Window, DateTime.UtcNow)
        }).ToList();
        ExtraWindowsList.Visibility = _data.HasExtraWindows ? Visibility.Visible : Visibility.Collapsed;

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

        // Signed out: one banner on top, last-known bars dimmed, and no second "error log" for the same problem
        var signedOut = _data.AuthRequired;
        SignedOutBanner.IsOpen = signedOut;
        SignedOutBanner.Visibility = signedOut ? Visibility.Visible : Visibility.Collapsed;
        if (signedOut)
        {
            SignedOutHint.Text = SignedOutHintFor(_data.Provider);
            SignInButton.Visibility = ProviderConstants.IsValidProvider(_data.Provider) ? Visibility.Visible : Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SignInButton,
                $"Sign in to {Helpers.ProviderIcons.GetDisplayName(_data.Provider)}");
        }
        var numbersOpacity = signedOut ? 0.55 : 1;
        SessionSection.Opacity = WeeklySection.Opacity = TertiarySection.Opacity = ExtraWindowsList.Opacity = numbersOpacity;

        // Error
        if (_data.HasError && !signedOut)
        {
            ErrorSection.Visibility = Visibility.Visible;
            ErrorTextBox.Text = _data.Error ?? string.Empty;
            var lastKnown = Helpers.StatusDetailCaption.LastKnownData(_data.UsageIsStale,
                _data.Session != null || _data.Weekly != null || _data.Tertiary != null || _data.HasExtraWindows,
                _data.LastSuccessfulFetch, now);
            SetLine(LastKnownDataText, lastKnown);
        }
        else
        {
            ErrorSection.Visibility = Visibility.Collapsed;
            SetLine(LastKnownDataText, string.Empty);
        }
    }

    private static string SignedOutHintFor(string provider)
    {
        var hint = AccountKey.IsValidProvider(provider) ? Helpers.AuthFailureDetector.GetSignInHint(provider) : string.Empty;
        return string.IsNullOrWhiteSpace(hint) ? "Sign in again to keep usage up to date." : hint;
    }

    private void OnSignInClicked(object sender, RoutedEventArgs e)
    {
        if (_data != null && ProviderConstants.IsValidProvider(_data.Provider)) SignInAction.Start(_data.Provider);
    }

    private static void SetLine(TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHistory(Controls.BurndownChart chart, string key, UsageWindow? window)
    {
        chart.Visibility = window != null ? Visibility.Visible : Visibility.Collapsed;
        if (window != null && _data != null)
            chart.Series = Helpers.BurndownBuilder.Build(_history?.Get(_data.Provider, key) ?? [], window, DateTime.UtcNow);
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
        _ => provider
    };
}
