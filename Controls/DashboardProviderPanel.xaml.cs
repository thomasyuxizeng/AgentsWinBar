using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Controls;

/// <summary>A label, a 0-100 bar and two values in columns of their own (tokens and share, cost and tokens).</summary>
public sealed record DashboardBarRow(string Label, string Value, string Second, double Percent);

/// <summary>One team member's part of the API credits spent: name, amount, share text and the share as a 0-100 bar. <paramref name="IsOthers"/> marks the folded "N others" row.</summary>
public sealed record DashboardApiUseRow(string Label, string Amount, string Share, double Percent, bool IsYou, bool IsOthers = false, string OfWhat = "of what was spent")
{
    public string AutomationName => $"{Label}, {Amount}, {Share} {OfWhat}";
}

/// <summary>A label and a value line (cost facts, diagnostics).</summary>
public sealed record DashboardFact(string Label, string Value);

/// <summary>
/// One provider's complete dashboard card. Binds to a <see cref="DashboardProvider"/>; the derived
/// presentation rows (token mix, model bars, fact lines) are built here, nothing is recomputed from raw data.
/// </summary>
public sealed partial class DashboardProviderPanel : UserControl
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data),
        typeof(DashboardProvider), typeof(DashboardProviderPanel), new PropertyMetadata(null, OnDataChanged));

    public DashboardProvider? Data
    {
        get => (DashboardProvider?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IReadOnlyList<DashboardBarRow> TokenRows { get; private set; } = [];
    public IReadOnlyList<DashboardBarRow> ModelRows { get; private set; } = [];
    public IReadOnlyList<DashboardFact> CostFacts { get; private set; } = [];
    public IReadOnlyList<DashboardApiUseRow> ApiUseRows { get; private set; } = [];
    public IReadOnlyList<DashboardApiUseRow> GeminiUseRows { get; private set; } = [];
    public int GeminiUseRowTotal => GeminiUseRows.Count;
    public int WindowCount => Data?.Windows.Count ?? 0;

    /// <summary>Window facts, cost breakdowns and the history footer.</summary>
    public bool ShowDetails { get; private set; }

    private const double SplitMinWidth = 580;
    /// <summary>The details add a column to each list.</summary>
    private const double SplitMinWidthWithDetails = 700;
    private const double RowGap = 14;
    private const double HeadingGap = 6;

    /// <summary>The details state per provider, kept while the app runs so reopening the dashboard keeps it.</summary>
    private static readonly Dictionary<string, bool> DetailsByProvider = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, DashboardWindowRow> _rows = new();
    private readonly List<WindowCaptions> _captions = [];
    /// <summary>Under the weekly bar: how many full sessions the week still holds and how last week ended.</summary>
    private readonly StackPanel _weekFacts;
    private readonly StackPanel _sessionsFact;
    private readonly TextBlock _sessionsValue;
    private readonly StackPanel _lastWeekFact;
    private readonly TextBlock _lastWeekValue;
    private string? _weekTip;
    /// <summary>In place of a bar where the allowance is not known: what was counted.</summary>
    private readonly StackPanel _countedFacts;
    private readonly TextBlock _requestsValue;
    private readonly TextBlock _tokensValue;
    private string _windowsLayout = string.Empty;
    private double _hostWidth;
    private bool _stacked;
    private bool _disposed;
    private bool _suppressFullRefresh;
    private string? _iconProviderId;
    private string? _handleTip;
    private string? _statusColorHex;
    private string? _freshnessTip;
    private string? _statusHeaderTip;
    private string? _apiUpdatedTip;
    private DashboardProvider? _currentData;

    public DashboardProvider? CurrentData => _currentData ?? Data;

    /// <summary>"Retry" was clicked on the failed refresh; the page refreshes.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>The header, which picks the card up; the page attaches the drag.</summary>
    internal DragHandle DragHandle => Handle;

    public DashboardProviderPanel()
    {
        InitializeComponent();
        _sessionsFact = Fact("Full sessions left", out _sessionsValue);
        _lastWeekFact = Fact("Last week", out _lastWeekValue);
        _weekFacts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Margin = new Thickness(0, 6, 0, 0), Background = DashboardFormat.TransparentBrush };
        _weekFacts.Children.Add(_sessionsFact);
        _weekFacts.Children.Add(_lastWeekFact);
        _countedFacts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Margin = new Thickness(0, 6, 0, 0), Background = DashboardFormat.TransparentBrush };
        _countedFacts.Children.Add(Fact("Requests", out _requestsValue));
        _countedFacts.Children.Add(Fact("Tokens", out _tokensValue));
        UpdateDetailsButton();
    }

    /// <summary>A quiet label and its value, side by side.</summary>
    private StackPanel Fact(string label, out TextBlock value)
    {
        value = new TextBlock { Style = (Style)Resources["FactValue"] };
        var fact = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Background = DashboardFormat.TransparentBrush };
        fact.Children.Add(new TextBlock { Text = label, Style = (Style)Resources["FactLabel"] });
        fact.Children.Add(value);
        return fact;
    }

    /// <summary>Stops child window rows/meters, detaches event handlers and compiled bindings.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        WindowsHost.SizeChanged -= OnWindowsHostSizeChanged;
        DetailsButton.Click -= OnDetailsClicked;
        ApiOpenSettingsButton.Click -= OnOpenApiSettingsClicked;

        RetryRequested = null;
        SignedOutNotice.Cleanup();
        FailedNotice.Cleanup();
        IncidentNotice.Cleanup();

        ApiMeter.Cleanup();
        Limits.Cleanup();
        foreach (var row in _rows.Values) row.Cleanup();
        _rows.Clear();
        _captions.Clear();
        WindowsHost.Children.Clear();
        WindowsHost.ColumnDefinitions.Clear();

        ApiUseList.ItemsSource = null;
        ApiUseList.ItemTemplate = null;
        GeminiUseList.ItemsSource = null;
        GeminiUseList.ItemTemplate = null;
        TokenMixList.ItemsSource = null;
        TokenMixList.ItemTemplate = null;
        TopModelsList.ItemsSource = null;
        TopModelsList.ItemTemplate = null;
        CostFactsList.ItemsSource = null;
        CostFactsList.ItemTemplate = null;
        TokenRows = ModelRows = [];
        CostFacts = [];
        ApiUseRows = GeminiUseRows = [];
        _costRowsData = null;
        _costRowsBuilt = false;
        ProviderIcon.Data = null;
        StatusDot.Fill = null;
        ToolTipService.SetToolTip(Handle, null);
        ToolTipService.SetToolTip(FreshnessGrid, null);
        ToolTipService.SetToolTip(StatusHeaderPanel, null);
        ToolTipService.SetToolTip(ApiOkPanel, null);
        _iconProviderId = null;
        _handleTip = null;
        _statusColorHex = null;
        _freshnessTip = null;
        _statusHeaderTip = null;
        _apiUpdatedTip = null;
        _currentData = null;

        Bindings?.StopTracking();
        SetValue(DataProperty, null);
        DataContext = null;
    }

    private void OnDetailsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowDetails = !ShowDetails;
            if (CurrentData?.Id is { Length: > 0 } id) DetailsByProvider[id] = ShowDetails;
            ApplyDetails();
        }
        catch (Exception ex) { App.LogHandled("Dashboard details toggle failed", ex); }
    }

    private void OnSignInClicked(object? sender, EventArgs e)
    {
        if (CurrentData?.Id is { Length: > 0 } id && AccountKey.IsValidProvider(id)) SignInAction.Start(id);
    }

    private void OnRetryClicked(object? sender, EventArgs e) => RetryRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>No key or a rejected key: open Settings at the Anthropic API credits card.</summary>
    private void OnOpenApiSettingsClicked(object sender, RoutedEventArgs e)
    {
        try { SettingsWindow.OpenAtApiCredits(); }
        catch (Exception ex) { App.LogHandled("Opening Settings at the API credits card failed", ex); }
    }

    private void ApplyDetails()
    {
        if (_currentData != null && !ReferenceEquals(_currentData, Data))
        {
            _suppressFullRefresh = true;
            try
            {
                Data = _currentData;
            }
            finally
            {
                _suppressFullRefresh = false;
            }
        }
        var data = CurrentData;
        UpdateDetailsButton();
        BuildWindows(data);
        if (ShowDetails) BuildCostRows(data?.Cost);
        Bindings.Update();
    }

    private void UpdateDetailsButton()
    {
        var name = CurrentData?.DisplayName is { Length: > 0 } provider ? $" for {provider}" : string.Empty;
        DetailsText.Text = ShowDetails ? "Hide details" : "Show details";
        DetailsGlyph.Glyph = ShowDetails ? "" : "";   // chevron up / down
        AutomationProperties.SetName(DetailsButton, (ShowDetails ? "Hide details" : "Show details") + name);
        ToolTipService.SetToolTip(DetailsButton, ShowDetails
            ? "Hide the breakdowns"
            : "Show the time elapsed, the token mix, the models and the status page");
    }

    private void OnWindowsHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            _hostWidth = e.NewSize.Width;
            if (IsStacked() == _stacked) return;
            BuildWindows(CurrentData);
        }
        catch (Exception ex) { App.LogHandled("Dashboard window layout update failed", ex); }
    }

    /// <summary>Two columns need room; a narrow panel stacks them.</summary>
    private bool IsStacked() => _hostWidth > 0 && _hostWidth < (ShowDetails ? SplitMinWidthWithDetails : SplitMinWidth);

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var panel = (DashboardProviderPanel)d;
        if (panel._disposed || panel._suppressFullRefresh) return;
        panel._currentData = panel.Data;
        panel.Refresh();
    }

    public void ApplyClockTick(DashboardProvider updated)
    {
        if (_disposed) return;
        _currentData = updated;
        RefreshTimesCore(updated, updated.Windows);
    }

    public void RefreshTimes()
    {
        if (_disposed || CurrentData is not { } data) return;
        RefreshTimesCore(data, null);
    }

    private void RefreshTimesCore(DashboardProvider data, IReadOnlyList<DashboardWindow>? updatedWindows)
    {
        var freshness = DashboardFormat.FreshnessLine(data);
        if (DashboardFormat.VisFresh(data) == Visibility.Visible &&
            !string.Equals(FreshnessFreshText.Text, freshness, StringComparison.Ordinal))
            FreshnessFreshText.Text = freshness;
        if (DashboardFormat.VisStale(data) == Visibility.Visible &&
            !string.Equals(FreshnessStaleText.Text, freshness, StringComparison.Ordinal))
            FreshnessStaleText.Text = freshness;

        var freshnessTip = DashboardFormat.FreshnessTip(data);
        if (!string.Equals(_freshnessTip, freshnessTip, StringComparison.Ordinal))
        {
            _freshnessTip = freshnessTip;
            ToolTipService.SetToolTip(FreshnessGrid, string.IsNullOrEmpty(freshnessTip) ? null : freshnessTip);
        }

        if (StatusHeaderPanel.Visibility == Visibility.Visible)
        {
            var statusTip = DashboardFormat.StatusHeaderTip(data);
            if (!string.Equals(_statusHeaderTip, statusTip, StringComparison.Ordinal))
            {
                _statusHeaderTip = statusTip;
                ToolTipService.SetToolTip(StatusHeaderPanel, string.IsNullOrEmpty(statusTip) ? null : statusTip);
            }
        }

        UpdateNotices(data);

        if (data.ApiCredits is { State: ApiCreditsState.Ok } api)
        {
            var apiUpdatedTip = DashboardFormat.ApiUpdatedTip(api);
            if (!string.Equals(_apiUpdatedTip, apiUpdatedTip, StringComparison.Ordinal))
            {
                _apiUpdatedTip = apiUpdatedTip;
                ToolTipService.SetToolTip(ApiOkPanel, string.IsNullOrEmpty(apiUpdatedTip) ? null : apiUpdatedTip);
            }
            if (api.IsStale)
            {
                var apiStale = DashboardFormat.ApiStaleText(api);
                if (!string.Equals(ApiStaleTextBlock.Text, apiStale, StringComparison.Ordinal))
                    ApiStaleTextBlock.Text = apiStale;
            }
            ShowApiLine(api);
        }

        if (data.GeminiApi is { State: GeminiApiSpendState.Ok })
        {
            var geminiCaption = DashboardFormat.GeminiCaption(data.GeminiApi);
            if (!string.Equals(GeminiCaptionText.Text, geminiCaption, StringComparison.Ordinal))
                GeminiCaptionText.Text = geminiCaption;
        }

        if (data.Cost is { IsStale: true })
        {
            var costStale = DashboardFormat.CostStale(data.Cost);
            if (!string.Equals(CostStaleText.Text, costStale, StringComparison.Ordinal))
                CostStaleText.Text = costStale;
        }

        if (updatedWindows != null)
        {
            var oldReading = DashboardGlance.OldReadingUtc(data);
            foreach (var window in updatedWindows)
            {
                if (!_rows.TryGetValue(window.Key, out var row)) continue;
                row.SetContext(oldReading, IsExternal(window));
                row.ApplyClockTick(window);
            }
        }
        else
        {
            foreach (var row in _rows.Values) row.RefreshTimes();
        }
        ShowLimits(data);
    }

    private void Refresh()
    {
        var data = Data;
        if (Content is UIElement content) content.Visibility = data == null ? Visibility.Collapsed : Visibility.Visible;
        if (data != null && !string.Equals(_iconProviderId, data.Id, StringComparison.Ordinal))
        {
            _iconProviderId = data.Id;
            ProviderIcon.Data = DashboardFormat.Icon(data.Id);
        }
        var handleTip = string.IsNullOrWhiteSpace(data?.Plan) ? $"{data?.DisplayName}\nDrag to move this card" : $"{data.DisplayName} · {data.Plan}\nDrag to move this card";
        if (!string.Equals(_handleTip, handleTip, StringComparison.Ordinal))
        {
            _handleTip = handleTip;
            ToolTipService.SetToolTip(Handle, handleTip);
        }
        var hex = ProviderStatusPresentation.ColorHex(data?.ServiceStatus);
        if (!string.Equals(_statusColorHex, hex, StringComparison.Ordinal))
        {
            _statusColorHex = hex;
            StatusDot.Fill = ProviderStatusVisuals.CreateBrush(data?.ServiceStatus);
        }

        var freshnessTip = DashboardFormat.FreshnessTip(data);
        if (!string.Equals(_freshnessTip, freshnessTip, StringComparison.Ordinal))
        {
            _freshnessTip = freshnessTip;
            ToolTipService.SetToolTip(FreshnessGrid, string.IsNullOrEmpty(freshnessTip) ? null : freshnessTip);
        }
        var statusTip = DashboardFormat.StatusHeaderTip(data);
        if (!string.Equals(_statusHeaderTip, statusTip, StringComparison.Ordinal))
        {
            _statusHeaderTip = statusTip;
            ToolTipService.SetToolTip(StatusHeaderPanel, string.IsNullOrEmpty(statusTip) ? null : statusTip);
        }
        var apiUpdatedTip = data?.ApiCredits is { State: ApiCreditsState.Ok } api ? DashboardFormat.ApiUpdatedTip(api) : null;
        if (!string.Equals(_apiUpdatedTip, apiUpdatedTip, StringComparison.Ordinal))
        {
            _apiUpdatedTip = apiUpdatedTip;
            ToolTipService.SetToolTip(ApiOkPanel, string.IsNullOrEmpty(apiUpdatedTip) ? null : apiUpdatedTip);
        }

        var details = data?.Id is { Length: > 0 } id && DetailsByProvider.TryGetValue(id, out var open) && open;
        ShowDetails = details;
        UpdateDetailsButton();
        BuildWindows(data);
        BuildCostRows(data?.Cost);
        UpdateNotices(data);
        if (data?.ApiCredits is { State: ApiCreditsState.Ok } credited) ShowApiLine(credited);
        BuildApiUseRows(data?.ApiCredits);
        BuildGeminiUseRows(data?.GeminiApi);

        var creditsText = data?.Credits is { } credits
            ? $"Credits  {credits.Used:0.##} of {credits.Limit:0.##} used"
            : string.Empty;
        if (!string.Equals(CreditsText.Text, creditsText, StringComparison.Ordinal))
            CreditsText.Text = creditsText;

        Bindings.Update();
    }

    /// <summary>What is wrong with the account, one row each: no sign-in, a failed refresh (unless that is why), an incident at the provider.</summary>
    private void UpdateNotices(DashboardProvider? data)
    {
        var name = data?.DisplayName ?? string.Empty;
        if (data != null && DashboardGlance.IsSignedOut(data))
            SignedOutNotice.Show("Signed out", data.AccountFolder ?? string.Empty, data.AuthHint,
                AccountKey.IsValidProvider(data.Id) ? ("Sign in", $"Sign in to {name}") : null);
        else SignedOutNotice.Hide();

        if (DashboardFormat.HasFetchError(data))
            FailedNotice.Show("Refresh failed", RefreshFailure.Short(data!.Error), data.Error, ("Retry", $"Refresh {name} again"));
        else FailedNotice.Hide();

        if (DashboardFormat.HasIncident(data))
            IncidentNotice.Show(DashboardFormat.IncidentHeading(data), DashboardFormat.IncidentAge(data), DashboardFormat.IncidentBody(data),
                link: DashboardFormat.StatusUri(data!.ServiceStatus) is { } page ? ("Status page", page) : null,
                critical: ProviderStatusPresentation.Severity(data.ServiceStatus) == ProviderStatusSeverity.Error, wide: true);
        else IncidentNotice.Hide();
    }

    /// <summary>The credits' bar and "At reset" value: the same two layers and words as a usage window's.</summary>
    private void ShowApiLine(ApiCreditsInfo api)
    {
        var line = WindowLine.For(api, DateTime.UtcNow);
        ApiMeter.Show(line);
        DashboardFormat.SetText(ApiAtResetText, line.AtReset);
        // As in the table above: the chip, if any, is in Needs attention
        BarColours.Emphasise(ApiAtResetText, line.Emphasis == StateEmphasis.Chip ? StateEmphasis.Noted : line.Emphasis);
        // Over the budget the red amount beside the total already says it
        DashboardFormat.SetVisible(ApiAtResetFact, line.Mark != PaceMark.AtLimit);
    }

    private static bool IsExternal(DashboardWindow window) => window.Kind == DashboardWindowKind.Extra && WindowTitles.IsExternal(window.Title);

    /// <summary>
    /// Lays the usage windows out. A provider with an External pool (Gemini through Antigravity) gets two columns in a
    /// wide panel, its own models on the left and the pool's on the right; a narrow panel stacks them under a
    /// sub-heading. The windows are the rows of one table under one set of headings.
    /// </summary>
    private void BuildWindows(DashboardProvider? data)
    {
        var windows = data?.Windows ?? [];
        var hasExternal = windows.Any(IsExternal);
        _stacked = IsStacked();
        var split = !_stacked && hasExternal;
        var own = windows.Where(w => !IsExternal(w)).ToList();
        var external = windows.Where(IsExternal).ToList();
        var oldReading = DashboardGlance.OldReadingUtc(data);

        foreach (var window in windows)
        {
            if (!_rows.TryGetValue(window.Key, out var row))
            {
                row = new DashboardWindowRow { VerticalAlignment = VerticalAlignment.Top };
                _rows[window.Key] = row;
            }
            row.SetContext(oldReading, IsExternal(window));
            if (row.CurrentData != null && DashboardContent.WindowPanelStaticEquals(row.CurrentData, window))
                row.ApplyClockTick(window);
            else
                row.Data = window;
        }

        Limits.ShowDetails = ShowDetails;
        ShowLimits(data);
        ShowWeek(data?.Week, own.FirstOrDefault(w => w.Kind == DashboardWindowKind.Weekly), oldReading);

        ShowCounted(own.FirstOrDefault(w => !w.UsedPercentKnown)?.Counted);

        // Rows are only re-parented when the set of windows or the column split changes. The details toggle is applied in place,
        // so a row's meter is never unloaded in the middle of its reset animation.
        var layout = $"{split}|{Keys(own)}|{Keys(external)}|{data?.DisplayName}";
        if (layout != _windowsLayout)
        {
            _windowsLayout = layout;
            Rebuild();
        }
        Space(own);
        Space(external);
        foreach (var captions in _captions) captions.ShowDetails = ShowDetails;

        void Space(IReadOnlyList<DashboardWindow> list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var row = _rows[list[i].Key];
                var margin = new Thickness(0, i == 0 ? HeadingGap : RowGap, 0, 0);
                if (row.Margin != margin) row.Margin = margin;
                row.SetDetails(ShowDetails);
            }
        }

        void Rebuild()
        {
            foreach (var stale in _rows.Keys.Where(k => windows.All(w => w.Key != k)).ToList())
            {
                if (_rows.Remove(stale, out var staleRow)) staleRow.Cleanup();
            }
            foreach (var row in _rows.Values) if (row.Parent is Panel parent) parent.Children.Remove(row);
            if (_weekFacts.Parent is Panel weekParent) weekParent.Children.Remove(_weekFacts);
            if (_countedFacts.Parent is Panel countedParent) countedParent.Children.Remove(_countedFacts);
            WindowsHost.Children.Clear();
            WindowsHost.ColumnDefinitions.Clear();
            _captions.Clear();
            if (windows.Count == 0) return;

            var columns = split ? 2 : 1;
            for (var c = 0; c < columns; c++) WindowsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel Column(int column)
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                Grid.SetColumn(stack, column);
                WindowsHost.Children.Add(stack);
                return stack;
            }
            void AddRows(StackPanel stack, IEnumerable<DashboardWindow> list)
            {
                foreach (var w in list)
                {
                    stack.Children.Add(_rows[w.Key]);
                    if (w.Kind == DashboardWindowKind.Weekly) stack.Children.Add(_weekFacts);
                }
            }

            // The first list's headings serve a second one under it too
            var left = Column(0);
            left.Children.Add(Captions(hasExternal && own.Count > 0 ? $"{ProviderIcons.GetDisplayName(DashboardLayoutPlanner.BaseProvider(data!.Id))} models"
                : own.Count == 0 ? WindowTitles.ExternalGroup : string.Empty));
            AddRows(left, own);
            left.Children.Add(_countedFacts);
            if (external.Count == 0) return;
            if (split)
            {
                var right = Column(1);
                right.Children.Add(Captions(WindowTitles.ExternalGroup));
                AddRows(right, external);
                return;
            }
            if (own.Count > 0)
                left.Children.Add(new TextBlock { Text = WindowTitles.ExternalGroup, Style = (Style)Resources["SubHeading"], Margin = new Thickness(0, RowGap + 6, 0, 0) });
            AddRows(left, external);
        }

        static string Keys(IEnumerable<DashboardWindow> list) => string.Join(',', list.Select(w => $"{w.Key.Length}:{w.Key}"));
    }

    private void ShowCounted(CountedUse? counted)
    {
        DashboardFormat.SetText(_requestsValue, counted?.RequestsText ?? string.Empty);
        DashboardFormat.SetText(_tokensValue, counted?.TokensText ?? string.Empty);
        DashboardFormat.SetVisible(_countedFacts, counted != null);
    }

    private void ShowLimits(DashboardProvider? data)
    {
        var shown = data?.Windows.Count > 0 ? data : null;
        Limits.Show(shown?.SpendLimit, shown?.BankedResets, DateTime.UtcNow, DashboardGlance.OldReadingUtc(data));
    }

    /// <summary>The headings over a list of windows: what the list is, then the columns of <see cref="WindowHeader"/>.</summary>
    private WindowCaptions Captions(string title)
    {
        var captions = new WindowCaptions { IsTable = true, ShowDetails = ShowDetails, Title = title };
        _captions.Add(captions);
        return captions;
    }

    private void ShowWeek(WeekOutlook? week, DashboardWindow? weekly, DateTime? oldReadingUtc)
    {
        // What is left now cannot be told from an old reading; last week's figure does not age
        var sessions = weekly == null || oldReadingUtc != null ? string.Empty : WeekOutlookCalculator.SessionsLeft(week, weekly.UsedPercent);
        DashboardFormat.SetText(_sessionsValue, sessions);
        DashboardFormat.SetVisible(_sessionsFact, sessions.Length > 0);
        var last = week?.LastWeekUsedPercent is { } used ? $"{used:0}%" : string.Empty;
        DashboardFormat.SetText(_lastWeekValue, last);
        DashboardFormat.SetVisible(_lastWeekFact, last.Length > 0);
        DashboardFormat.SetVisible(_weekFacts, sessions.Length > 0 || last.Length > 0);
        var text = WeekOutlookCalculator.Text(oldReadingUtc != null && week != null ? week with { FullSessionsLeft = null } : week);
        if (text == _weekTip) return;
        _weekTip = text;
        // On the values too: a panel's own name is not always reached
        AutomationProperties.SetName(_weekFacts, text);
        AutomationProperties.SetName(_sessionsValue, text);
        AutomationProperties.SetName(_lastWeekValue, last.Length > 0 ? $"Last week {last} used" : string.Empty);
        ToolTipService.SetToolTip(_weekFacts, text.Length == 0 ? null : $"{text}\nEstimated from this account's own readings over the last 14 days");
    }

    private const int MaxApiUseRows = 5;
    private const decimal MinApiUseSpend = 0.005m;

    /// <summary>
    /// One row per contributor in the order given (You first); bars are each member's share of what was spent, so with "Other" they add up to all of it.
    /// Zero-spend teammates are dropped, at most <see cref="MaxApiUseRows"/> rows show and the rest fold into one "N others" row.
    /// </summary>
    private void BuildApiUseRows(ApiCreditsInfo? api)
    {
        var rows = ApiUseRowsFor(api);
        if (!ApiUseRows.SequenceEqual(rows)) ApiUseRows = rows;
    }

    /// <summary>How many "Used by" rows <paramref name="api"/> renders (for height estimates).</summary>
    internal static int ApiUseRowCount(ApiCreditsInfo? api) => ApiUseRowsFor(api).Count;

    private static List<DashboardApiUseRow> ApiUseRowsFor(ApiCreditsInfo? api)
    {
        if (api is not { State: ApiCreditsState.Ok, HasBreakdown: true }) return [];
        DashboardApiUseRow Row(string label, decimal spent, bool isYou, bool isOthers = false) => new(label,
            DashboardFormat.Money(spent, "USD"), DashboardFormat.ApiShare(spent, api.SpentUsd),
            api.SpentUsd > 0 ? Math.Clamp((double)(spent / api.SpentUsd) * 100, 0, 100) : 0, isYou, isOthers);

        var shown = api.Contributors.Where(c => c.IsYou || c.SpentUsd >= MinApiUseSpend).ToList();
        var rows = shown.Take(MaxApiUseRows).Select(c => Row(c.IsYou ? "You" : c.Name, c.SpentUsd, c.IsYou)).ToList();
        var rest = shown.Skip(MaxApiUseRows).ToList();
        if (rest.Count > 0) rows.Add(Row(rest.Count == 1 ? "1 other" : $"{rest.Count} others", rest.Sum(c => c.SpentUsd), false, isOthers: true));
        return rows;
    }

    /// <summary>"By model" rows for the Gemini API section; reassigned only when the sequence changed so the list does not flicker.</summary>
    private void BuildGeminiUseRows(GeminiApiSpendInfo? gemini)
    {
        var rows = GeminiUseRowsFor(gemini);
        if (!GeminiUseRows.SequenceEqual(rows)) GeminiUseRows = rows;
    }

    /// <summary>How many "By model" rows <paramref name="gemini"/> renders (for height estimates).</summary>
    internal static int GeminiUseRowCount(GeminiApiSpendInfo? gemini) => GeminiUseRowsFor(gemini).Count;

    /// <summary>How many route lines (AI Studio key, Vertex, Route not recorded) <paramref name="gemini"/> shows.</summary>
    internal static int GeminiRouteLineCount(GeminiApiSpendInfo? gemini) => gemini is not { State: GeminiApiSpendState.Ok } ? 0
        : new[] { gemini.AiStudioUsd, gemini.VertexUsd, gemini.UnrecordedRouteUsd }.Count(usd => usd >= DashboardFormat.GeminiMinShown);

    /// <summary>
    /// One row per model, largest first as given; bars are each model's share of the month's total. Zero-dollar models are
    /// dropped, at most <see cref="MaxApiUseRows"/> rows show and the rest fold into one "N others" row.
    /// </summary>
    private static List<DashboardApiUseRow> GeminiUseRowsFor(GeminiApiSpendInfo? gemini)
    {
        if (gemini is not { State: GeminiApiSpendState.Ok } || gemini.TotalUsd <= 0) return [];
        DashboardApiUseRow Row(string label, decimal usd, bool isOthers = false) => new(label,
            DashboardFormat.Money(usd, "USD"), DashboardFormat.ApiShare(usd, gemini.TotalUsd),
            Math.Clamp((double)(usd / gemini.TotalUsd) * 100, 0, 100), false, isOthers, "of this month's spend");

        var shown = gemini.Models.Where(m => m.Usd >= DashboardFormat.GeminiMinShown).ToList();
        var rows = shown.Take(MaxApiUseRows).Select(m => Row(DashboardFormat.GeminiModelLabel(m.Model), m.Usd)).ToList();
        var rest = shown.Skip(MaxApiUseRows).ToList();
        if (rest.Count > 0) rows.Add(Row(rest.Count == 1 ? "1 other" : $"{rest.Count} others", rest.Sum(m => m.Usd), isOthers: true));
        return rows;
    }

    private DashboardCost? _costRowsData;
    private bool _costRowsBuilt;

    private void BuildCostRows(DashboardCost? cost)
    {
        if (!ShowDetails) return;
        if (_costRowsBuilt && DashboardContent.CostContentEquals(_costRowsData, cost)) return;
        _costRowsBuilt = true;
        _costRowsData = cost;
        if (cost == null)
        {
            TokenRows = ModelRows = [];
            CostFacts = [];
            return;
        }

        var tokens = new (string Label, long Count)[]
        {
            ("Input", cost.InputTokens),
            ("Output", cost.OutputTokens),
            ("Cache read", cost.CacheReadTokens),
            ("Cache write", cost.CacheCreationTokens),
            ("Reasoning", cost.ReasoningTokens)
        }.Where(t => t.Count > 0).ToList();
        var tokenTotal = Math.Max(1, tokens.Sum(t => t.Count));
        var tokenRows = tokens.Select(t => new DashboardBarRow(t.Label,
            CostFormatter.Tokens(t.Count), Share(t.Count * 100.0 / tokenTotal), t.Count * 100.0 / tokenTotal)).ToList();

        var maxCost = cost.TopModels.Max(m => m.Cost ?? 0m, 0m);
        var maxTokens = Math.Max(1, cost.TopModels.Select(m => m.TotalTokens).DefaultIfEmpty(1).Max());
        var modelRows = cost.TopModels.Select(m => new DashboardBarRow(m.ModelName,
            m.Cost.HasValue ? CostFormatter.Money(m.Cost.Value, cost.Currency) : "Unpriced", CostFormatter.Tokens(m.TotalTokens),
            maxCost > 0 && m.Cost.HasValue ? (double)(m.Cost.Value / maxCost) * 100 : m.TotalTokens * 100.0 / maxTokens)).ToList();

        var facts = new List<DashboardFact>
        {
            new("Per active day", cost.AverageDailyCost.HasValue ? CostFormatter.Money(cost.AverageDailyCost.Value, cost.Currency) : "—"),
            new("Busiest day", cost.PeakDay is { } peak ? $"{CostFormatter.Money(peak.TotalCost, cost.Currency)} on {peak.Date:ddd d MMM}" : "—")
        };
        if (!TokenRows.SequenceEqual(tokenRows)) TokenRows = tokenRows;
        if (!ModelRows.SequenceEqual(modelRows)) ModelRows = modelRows;
        if (!CostFacts.SequenceEqual(facts)) CostFacts = facts;
    }

    private static string Share(double percent) => percent is > 0 and < 1 ? "<1%" : $"{percent:0}%";
}

internal static class DashboardLinq
{
    public static decimal Max<T>(this IEnumerable<T> source, Func<T, decimal> selector, decimal fallback) =>
        source.Select(selector).DefaultIfEmpty(fallback).Max();
}
