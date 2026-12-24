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
    public Helpers.WindowAccent Accent { get; set; }
    public double Percent { get; set; }
    public double TimePercent { get; set; } = -1;
    public Helpers.WindowLine Line { get; set; } = Helpers.WindowLine.Empty;
    public DateTime? ResetDetectedAtUtc { get; set; }
    public double? ResetFromUsedPercent { get; set; }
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

    public event EventHandler<UsageData>? DetailRequested;

    private string? _iconProvider;
    private List<CardExtraRow>? _extraRows;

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
        CostSummary.SetRows(Data.Cost != null ? Helpers.CostFormatter.CardRows(Data.Cost) : []);
        ToolTipService.SetToolTip(CostSummary, Data.Cost != null
            ? Helpers.CostFormatter.Summary(Data.Cost) + "\nList-price estimates, not billing." : null);
        var costFrom = Data.Cost?.LastSuccessfulFetch ?? Data.Cost?.FetchedAt;
        var costStale = Data.Cost is { HasData: true, IsStale: true } ? $"Costs {Helpers.StaleCaption.Old(costFrom, DateTime.UtcNow)}" : string.Empty;
        CostStaleText.Text = costStale;
        CostStaleRow.Visibility = costStale.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(CostStaleRow, costStale.Length > 0
            ? $"{Helpers.StaleCaption.CostText(true, costFrom, DateTime.UtcNow)}\n{Data.Cost?.StaleReason}".TrimEnd() : null);

        // Usage numbers that could not be refreshed: say how old they are (empty while fresh, and during the first refresh after start-up)
        var usageStale = Helpers.UsageStaleness.Short(Data, DateTime.UtcNow);
        UsageStaleText.Text = usageStale;
        UsageStaleRow.Visibility = usageStale.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(UsageStaleRow, usageStale.Length > 0
            ? $"{Helpers.UsageStaleness.Caption(Data, DateTime.UtcNow)}\n{Helpers.UsageStaleness.Tooltip(Data, DateTime.UtcNow)}" : null);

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

        var now = DateTime.UtcNow;
        var extraRows = extras.Select(x => new CardExtraRow
        {
            Accent = Helpers.WindowAccents.FromTitle(x.Title),
            Percent = x.Window.Percent,
            TimePercent = x.Window.ElapsedPercent ?? -1,
            Line = Helpers.WindowLine.For(x.Title, x.Window, now),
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
            WeeklySection.Margin = new Thickness(0, hasSessionData ? 10 : 0, 0, 0);

            // Session data
            if (hasSessionData)
            {
                SessionSection.Visibility = Visibility.Visible;
                ShowWindow(SessionHeader, SessionMeter, Data.SessionLabel, Data.Session!, now);
            }
            else
            {
                SessionSection.Visibility = Visibility.Collapsed;
            }

            // Weekly data
            if (hasWeeklyData)
            {
                WeeklySection.Visibility = Visibility.Visible;
                ShowWindow(WeeklyHeader, WeeklyMeter, Data.WeeklyLabel, Data.Weekly!, now);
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

    private static void ShowWindow(WindowHeader header, UsageMeter meter, string label, UsageWindow window, DateTime now)
    {
        var line = Helpers.WindowLine.For(label, window, now);
        header.Line = line;
        meter.Percent = window.Percent;
        meter.TimePercent = window.ElapsedPercent ?? -1;
        meter.HeadingPercent = line.HeadingPercent;
        meter.Tip = line.Tip;
        meter.ResetFromPercent = window.ResetFromUsedPercent;
        meter.ResetDetectedAtUtc = window.ResetDetectedAtUtc;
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
