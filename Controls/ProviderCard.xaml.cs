using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Controls;

/// <summary>
/// One extra usage window on a provider card (e.g. "Fable only").
/// </summary>
public sealed record CardExtraRow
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

    /// <summary>Shared label column width of the card, so every bar ends at the same x.</summary>
    public double LabelWidth { get; set; }
}

/// <summary>
/// A card control for displaying provider usage data.
/// </summary>
public sealed partial class ProviderCard : UserControl
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(
            nameof(Data),
            typeof(UsageData),
            typeof(ProviderCard),
            new PropertyMetadata(null, OnDataChanged));

    public UsageData? Data
    {
        get => (UsageData?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>
    /// The label column width shared by every card on the flyout (the widest label of any provider, see
    /// <see cref="LabelColumnWidthFor"/>), so the bars of all cards end at the same x. A card's own labels can only widen it.
    /// </summary>
    public static readonly DependencyProperty SharedLabelWidthProperty =
        DependencyProperty.Register(
            nameof(SharedLabelWidth),
            typeof(double),
            typeof(ProviderCard),
            new PropertyMetadata(0d, OnDataChanged));

    public double SharedLabelWidth
    {
        get => (double)GetValue(SharedLabelWidthProperty);
        set => SetValue(SharedLabelWidthProperty, value);
    }

    public event EventHandler<UsageData>? DetailRequested;

    private string? _iconProvider;
    private List<CardExtraRow>? _extraRows;
    private string? _lastSessionLabel;
    private string? _lastWeeklyLabel;
    private string[]? _lastExtraTitles;
    private double _lastLabelScale;
    private double _lastLabelWidth;
    private double _lastAppliedLabelWidth;

    [ThreadStatic]
    private static Dictionary<(double Scale, string Label), double>? _labelWidthCache;
    [ThreadStatic]
    private static TextBlock? _labelProbe;

    public ProviderCard()
    {
        InitializeComponent();
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ProviderCard card)
        {
            card.UpdateUI();
        }
    }

    private void OnCardClicked(object sender, RoutedEventArgs e)
    {
        try { if (Data != null) DetailRequested?.Invoke(this, Data); }
        catch (Exception ex) { App.LogHandled("Opening the provider details failed", ex); }
    }

    private void UpdateUI()
    {
        if (Data == null)
        {
            return;
        }

        // Provider icon (parsed once per provider and logo set: the card is updated in place on every refresh)
        var iconKey = $"{Data.Provider}|{Helpers.ProviderLogoPaths.Classic}";
        if (!string.Equals(_iconProvider, iconKey, StringComparison.Ordinal))
        {
            ProviderIcon.Data = Helpers.ProviderIcons.GetGeometry(Data.Provider);
            _iconProvider = iconKey;
        }

        // Provider name
        // An additional account carries its label: "Gemini · Work"
        var name = Helpers.ProviderIcons.WithAccount(FormatProviderName(Helpers.ProviderIcons.BaseProvider(Data.Provider)), Data.AccountLabel);
        if (!string.Equals(ProviderName.Text, name, StringComparison.Ordinal))
        {
            ProviderName.Text = name;
            // Only a label can be too long for the header
            ToolTipService.SetToolTip(ProviderName, string.IsNullOrWhiteSpace(Data.AccountLabel) ? null : name);
        }
        var narration = Helpers.CardNarration.Card(name, Data, DateTime.UtcNow);
        if (!string.Equals(AutomationProperties.GetName(CardButton), narration, StringComparison.Ordinal)) AutomationProperties.SetName(CardButton, narration);

        CostSummary.Visibility = Data.Cost?.HasData == true ? Visibility.Visible : Visibility.Collapsed;
        CostSummary.Text = Data.Cost != null ? Helpers.CostFormatter.CardSummary(Data.Cost) : string.Empty;
        ToolTipService.SetToolTip(CostSummary, Data.Cost != null
            ? Helpers.CostFormatter.Summary(Data.Cost) + "\nList-price estimates, not billing." : null);
        var costStale = Data.Cost?.HasData == true
            ? Helpers.StaleCaption.CostText(Data.Cost.IsStale, Data.Cost.LastSuccessfulFetch ?? Data.Cost.FetchedAt, DateTime.UtcNow)
            : string.Empty;
        CostStaleText.Text = costStale;
        CostStaleRow.Visibility = costStale.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(CostStaleRow, costStale.Length > 0 ? Data.Cost?.StaleReason : null);

        // Usage numbers that could not be refreshed: say how old they are (empty while fresh, and during the first refresh after start-up)
        var usageStale = Helpers.UsageStaleness.Caption(Data, DateTime.UtcNow);
        UsageStaleText.Text = usageStale;
        UsageStaleRow.Visibility = usageStale.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(UsageStaleRow, usageStale.Length > 0 ? Helpers.UsageStaleness.Tooltip(Data, DateTime.UtcNow) : null);

        // Collapsed as a whole when it has nothing to say, or its margin would leave a gap under the bars
        NotesPanel.Visibility = usageStale.Length > 0 || Data.Cost?.HasData == true ? Visibility.Visible : Visibility.Collapsed;

        var isLoading = Data.IsLoading;

        // Update status indicator
        StatusNormal.Visibility = Visibility.Collapsed;
        StatusLoading.Visibility = Visibility.Collapsed;
        StatusNormal.Fill = ProviderStatusVisuals.Brush(Data.ServiceStatus);
        ToolTipService.SetToolTip(StatusNormal, Helpers.StatusDetailCaption.Tooltip(Data.ServiceStatus, DateTime.UtcNow));

        if (isLoading)
        {
            StatusLoading.Visibility = Visibility.Visible;
        }
        else
        {
            StatusNormal.Visibility = Visibility.Visible;
        }
        // Spin only while visible: a collapsed ring that stays active keeps the compositor drawing frames
        if (StatusLoading.IsActive != isLoading) StatusLoading.IsActive = isLoading;

        // Show data if available (even during loading/refresh)
        var hasSessionData = Data.Session != null;
        var hasWeeklyData = Data.Weekly != null;
        var hasAnyData = hasSessionData || hasWeeklyData;

        // Extra windows (Fable, External, ...) get their own bars under session/weekly
        var extras = hasAnyData ? Data.ExtraWindows : [];

        // Right-aligned labels share one width, so the bars of session, weekly and the extras line up, within this card
        // and (through SharedLabelWidth) with the other cards
        var labelWidth = Math.Min(MaxLabelWidth, Math.Max(LabelColumnWidth(Data.SessionLabel, Data.WeeklyLabel, extras), SharedLabelWidth));
        if (labelWidth != _lastAppliedLabelWidth)
        {
            _lastAppliedLabelWidth = labelWidth;
            SessionLabelText.MinWidth = WeeklyLabelText.MinWidth = labelWidth;
        }
        var extraRows = extras.Select(x => new CardExtraRow
        {
            Title = x.Title,
            LabelWidth = labelWidth,
            Accent = Helpers.WindowAccents.FromTitle(x.Title),
            Percent = x.Window.Percent,
            TimePercent = x.Window.ElapsedPercent ?? -1,
            PaceText = x.Window.PaceSummary,
            PercentText = x.Window.PercentText,
            ResetText = x.Window.ResetText,
            ResetDetectedAtUtc = x.Window.ResetDetectedAtUtc,
            ResetFromUsedPercent = x.Window.ResetFromUsedPercent
        }).ToList();
        // Unchanged extra rows keep their bars; only a change recreates them
        if (_extraRows == null || !_extraRows.SequenceEqual(extraRows))
        {
            _extraRows = extraRows;
            ExtraList.ItemsSource = extraRows;
        }
        ExtraList.Visibility = extras.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (hasAnyData)
        {
            // Show data sections
            NoNumbersPanel.Visibility = Visibility.Collapsed;
            WeeklySection.Margin = new Thickness(0, hasSessionData ? 6 : 0, 0, 0);

            // Update labels based on provider
            SessionLabelText.Text = Data.SessionLabel;
            WeeklyLabelText.Text = Data.WeeklyLabel;

            // Session data
            if (hasSessionData)
            {
                SessionSection.Visibility = Visibility.Visible;
                SessionMeter.Percent = Data.Session!.Percent;
                SessionMeter.TimePercent = Data.Session.ElapsedPercent ?? -1;
                SessionMeter.PaceText = Data.Session.PaceSummary;
                SessionPercentText.Text = Data.Session.PercentText;
                SessionTimeText.Text = Data.Session.ResetText;
                SessionMeter.ResetFromPercent = Data.Session.ResetFromUsedPercent;
                SessionMeter.ResetDetectedAtUtc = Data.Session.ResetDetectedAtUtc;
            }
            else
            {
                SessionSection.Visibility = Visibility.Collapsed;
            }

            // Weekly data
            if (hasWeeklyData)
            {
                WeeklySection.Visibility = Visibility.Visible;
                WeeklyMeter.Percent = Data.Weekly!.Percent;
                WeeklyMeter.TimePercent = Data.Weekly.ElapsedPercent ?? -1;
                WeeklyMeter.PaceText = Data.Weekly.PaceSummary;
                WeeklyPercentText.Text = Data.Weekly.PercentText;
                WeeklyTimeText.Text = Data.Weekly.ResetText;
                WeeklyMeter.ResetFromPercent = Data.Weekly.ResetFromUsedPercent;
                WeeklyMeter.ResetDetectedAtUtc = Data.Weekly.ResetDetectedAtUtc;
            }
            else
            {
                WeeklySection.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            // Nothing to draw: say why (signed out, failed, still loading, nothing reported)
            SessionSection.Visibility = Visibility.Collapsed;
            WeeklySection.Visibility = Visibility.Collapsed;
            NoNumbersPanel.Visibility = Visibility.Visible;
            NoNumbersText.Text = Helpers.CardNarration.NoNumbers(Data);
            var problem = Helpers.CardNarration.IsProblem(Data);
            NoNumbersMark.Visibility = problem ? Visibility.Visible : Visibility.Collapsed;
            NoNumbersPanel.ColumnSpacing = problem ? 6 : 0;
            var detail = problem ? Helpers.CardNarration.ProblemDetail(Data) : string.Empty;
            ToolTipService.SetToolTip(NoNumbersPanel, detail.Length > 0 ? detail : null);
        }
    }

    private const double MinLabelWidth = 48;
    private const double MaxLabelWidth = 96;

    /// <summary>The width of the widest label (caption style), within the card's label limits.</summary>
    private double LabelColumnWidth(string sessionLabel, string weeklyLabel, IReadOnlyList<ExtraUsageWindow> extras)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        if (_lastLabelWidth > 0 &&
            scale == _lastLabelScale &&
            string.Equals(sessionLabel, _lastSessionLabel, StringComparison.Ordinal) &&
            string.Equals(weeklyLabel, _lastWeeklyLabel, StringComparison.Ordinal) &&
            ExtraTitlesMatch(extras, _lastExtraTitles))
        {
            return _lastLabelWidth;
        }

        var result = MeasureLabelColumn(sessionLabel, weeklyLabel, extras, scale);
        _lastLabelScale = scale;
        _lastSessionLabel = sessionLabel;
        _lastWeeklyLabel = weeklyLabel;
        if (extras.Count == 0)
        {
            _lastExtraTitles = Array.Empty<string>();
        }
        else
        {
            var titles = new string[extras.Count];
            for (var i = 0; i < extras.Count; i++) titles[i] = extras[i].Title;
            _lastExtraTitles = titles;
        }
        _lastLabelWidth = result;
        return result;
    }

    /// <summary>
    /// The label column width the card for <paramref name="data"/> needs (the same labels the card shows), so the flyout
    /// can give every card the widest one. Measured once per label and scale (cached), on the UI thread.
    /// </summary>
    internal static double LabelColumnWidthFor(UsageData data, double scale)
    {
        var extras = data.Session != null || data.Weekly != null ? data.ExtraWindows : [];
        return MeasureLabelColumn(data.SessionLabel, data.WeeklyLabel, extras, scale);
    }

    private static double MeasureLabelColumn(string sessionLabel, string weeklyLabel, IReadOnlyList<ExtraUsageWindow> extras, double scale)
    {
        var style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        var cache = _labelWidthCache ??= new Dictionary<(double Scale, string Label), double>();
        var widest = MinLabelWidth;
        widest = Math.Max(widest, MeasureLabel(sessionLabel, scale, style, cache));
        widest = Math.Max(widest, MeasureLabel(weeklyLabel, scale, style, cache));
        for (var i = 0; i < extras.Count; i++)
        {
            widest = Math.Max(widest, MeasureLabel(extras[i].Title, scale, style, cache));
        }
        return Math.Min(MaxLabelWidth, Math.Ceiling(widest));
    }

    private static bool ExtraTitlesMatch(IReadOnlyList<ExtraUsageWindow> extras, string[]? cached)
    {
        if (cached == null || cached.Length != extras.Count) return false;
        for (var i = 0; i < extras.Count; i++)
        {
            if (!string.Equals(extras[i].Title, cached[i], StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static double MeasureLabel(string label, double scale, Style style, Dictionary<(double Scale, string Label), double> cache)
    {
        if (string.IsNullOrEmpty(label)) return 0;
        var key = (scale, label);
        if (cache.TryGetValue(key, out var cached)) return cached;

        _labelProbe ??= new TextBlock { TextWrapping = TextWrapping.NoWrap };
        if (!ReferenceEquals(_labelProbe.Style, style)) _labelProbe.Style = style;
        _labelProbe.Text = label;
        _labelProbe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = _labelProbe.DesiredSize.Width;

        if (cache.Count >= 256) cache.Clear();
        cache[key] = width;
        return width;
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
