using AgentsWinBar.Models;
using AgentsWinBar.Views;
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
    /// <summary>Over the first window of a pool of its own; empty for the others.</summary>
    public string Group { get; set; } = string.Empty;
    public Visibility GroupVisibility => Group.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        // No room for "DeepSeek · Vercel" beside the headings, and the logo already says DeepSeek
        var shown = Helpers.DeepSeekReadings.IsDeepSeek(Data.Provider) && Data.AccountLabel is { Length: > 0 } route ? route : name;
        if (!string.Equals(ProviderName.Text, shown, StringComparison.Ordinal))
        {
            ProviderName.Text = shown;
            // Only a label can be too long for the header
            ToolTipService.SetToolTip(ProviderName, string.IsNullOrWhiteSpace(Data.AccountLabel) ? null : name);
        }
        var now = DateTime.UtcNow;
        var narration = Helpers.CardNarration.Card(name, Data, now);
        if (!string.Equals(AutomationProperties.GetName(CardButton), narration, StringComparison.Ordinal)) AutomationProperties.SetName(CardButton, narration);

        CostSummary.Visibility = Data.Cost?.HasData == true ? Visibility.Visible : Visibility.Collapsed;
        CostSummary.SetRows(Data.Cost != null ? Helpers.CostFormatter.CardRows(Data.Cost) : []);
        ToolTipService.SetToolTip(CostSummary, Data.Cost != null
            ? Helpers.CostFormatter.Summary(Data.Cost) + "\nAt list prices, not your bill." : null);
        var costFrom = Data.Cost?.LastSuccessfulFetch ?? Data.Cost?.FetchedAt;
        var costStale = Data.Cost is { HasData: true, IsStale: true } ? $"Costs {Helpers.StaleCaption.Old(costFrom, DateTime.UtcNow)}" : string.Empty;
        CostStaleText.Text = costStale;
        CostStaleRow.Visibility = costStale.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(CostStaleRow, costStale.Length > 0
            ? $"{Helpers.StaleCaption.CostText(true, costFrom, DateTime.UtcNow)}\n{Data.Cost?.StaleReason}".TrimEnd() : null);

        // What is wrong with the account, in the corner; the headings give way to it
        var state = Helpers.CardNarration.State(Data, now);
        AccountState.Set(state);
        var stateTip = string.Join('\n', new[] { Helpers.UsageStaleness.Caption(Data, now), Helpers.UsageStaleness.Tooltip(Data, now) }.Where(t => t.Length > 0));
        if (stateTip.Length == 0 && state != null) stateTip = Helpers.CardNarration.ProblemDetail(Data);
        ToolTipService.SetToolTip(AccountState, stateTip.Length > 0 ? stateTip : null);
        Grid.SetRow(Captions, state != null ? 1 : 0);

        var incident = Helpers.ProviderStatusPresentation.IsIncident(Data.ServiceStatus);
        DashboardFormat.SetVisible(IncidentRow, incident);
        if (incident)
        {
            IncidentDot.Fill = ProviderStatusVisuals.Brush(Data.ServiceStatus);
            DashboardFormat.SetText(IncidentText, Helpers.ProviderStatusPresentation.Description(Data.ServiceStatus));
            ToolTipService.SetToolTip(IncidentRow, Helpers.StatusDetailCaption.Tooltip(Data.ServiceStatus, now));
        }

        // Collapsed as a whole when it has nothing to say, or its margin would leave a gap under the bars
        NotesPanel.Visibility = incident || Data.Cost?.HasData == true ? Visibility.Visible : Visibility.Collapsed;

        var isLoading = Data.IsLoading;

        DashboardFormat.SetVisible(StatusLoading, isLoading);
        // Spin only while visible: a collapsed ring that stays active keeps the compositor drawing frames
        if (StatusLoading.IsActive != isLoading) StatusLoading.IsActive = isLoading;

        // Show data if available (even during loading/refresh)
        var hasSessionData = Data.Session != null;
        var hasWeeklyData = Data.Weekly != null;
        var hasAnyData = hasSessionData || hasWeeklyData;

        // Extra windows (Fable, External, ...) get their own bars under session/weekly
        var extras = hasAnyData ? Data.ExtraWindows : [];

        var oldReading = Helpers.UsageStaleness.OldReadingUtc(Data);
        var firstExternal = extras.FirstOrDefault(x => Helpers.WindowTitles.IsExternal(x.Title));
        var extraRows = extras.OrderBy(x => Helpers.WindowTitles.IsExternal(x.Title)).Select(x => new CardExtraRow
        {
            Group = ReferenceEquals(x, firstExternal) ? Helpers.WindowTitles.ExternalGroup : string.Empty,
            Line = Helpers.WindowLine.For(x.Title, x.Window, now, oldReadingUtc: oldReading, locked: Helpers.WindowLocks.Extra(Data, x, now)) with { Title = Helpers.WindowTitles.InGroup(x.Title) },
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

        DashboardFormat.SetVisible(Captions, hasAnyData);
        StateDetailText.Set(hasAnyData ? Helpers.CardNarration.StateDetail(Data, now) : null);
        Limits.Show(hasAnyData ? Data.SpendLimit : null, hasAnyData ? Data.BankedResets : null, now, oldReading);
        SessionSection.Opacity = WeeklySection.Opacity = ExtraList.Opacity = Limits.Opacity = oldReading != null ? DashboardFormat.OldNumbersOpacity : 1;
        if (hasAnyData)
        {
            // Show data sections
            NoNumbersText.Visibility = Visibility.Collapsed;
            WeeklySection.Margin = new Thickness(0, hasSessionData ? 10 : 0, 0, 0);

            // Session data
            if (hasSessionData)
            {
                SessionSection.Visibility = Visibility.Visible;
                ShowWindow(SessionHeader, SessionMeter, Data.SessionLabel, Data.Session!, now, oldReading, Helpers.WindowLocks.Session(Data, now));
            }
            else
            {
                SessionSection.Visibility = Visibility.Collapsed;
            }

            // Weekly data
            if (hasWeeklyData)
            {
                WeeklySection.Visibility = Visibility.Visible;
                ShowWindow(WeeklyHeader, WeeklyMeter, Data.WeeklyLabel, Data.Weekly!, now, oldReading);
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
            DashboardFormat.SetText(NoNumbersText, Helpers.CardNarration.NoNumbers(Data));
            DashboardFormat.SetVisible(NoNumbersText, NoNumbersText.Text.Length > 0);
        }
        // A signed-out card can be its header alone
        HeaderGrid.Margin = new Thickness(0, 0, 0, hasAnyData || NoNumbersText.Text.Length > 0 ? 8 : NotesPanel.Visibility == Visibility.Visible ? -2 : 0);
    }

    private static void ShowWindow(WindowHeader header, UsageMeter meter, string label, UsageWindow window, DateTime now, DateTime? oldReading, WindowLock? locked = null)
    {
        var line = Helpers.WindowLine.For(label, window, now, oldReadingUtc: oldReading, locked: locked);
        header.Line = line;
        meter.Show(line);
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
        Helpers.DeepSeekReadings.Id => "DeepSeek",
        _ => provider
    };
}
