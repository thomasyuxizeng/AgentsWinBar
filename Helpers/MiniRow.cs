using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Helpers;

/// <summary>One provider on a compact widget (the taskbar strip or the overlay): its logo, the account's name, and two named bars.</summary>
public class MiniRow : InPlaceRow
{
    public string Name { get; set; } = string.Empty;
    /// <summary>An additional account's own name, under the logo; empty for the main account.</summary>
    public string AccountLabel { get; set; } = string.Empty;
    public Visibility AccountVisibility => AccountLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Brush StatusBrush { get; set; } = null!;
    public Visibility IncidentVisibility { get; set; }
    public string StatusDescription { get; set; } = string.Empty;
    [KeepOnUpdate] public Geometry Icon { get; set; } = null!;
    public string SessionLabel { get; set; } = string.Empty;
    public string WeeklyLabel { get; set; } = string.Empty;
    public WindowLine SessionLine { get; set; } = WindowLine.Empty;
    public WindowLine WeeklyLine { get; set; } = WindowLine.Empty;
    /// <summary>The selected windows, including their session-only ResetDetectedAtUtc signals.</summary>
    public UsageWindow? SessionWindow { get; set; }
    public UsageWindow? WeeklyWindow { get; set; }
    /// <summary>The numbers' colours: amber and red by state, else the theme's text.</summary>
    public Brush SessionBrush { get; set; } = null!;
    public Brush WeeklyBrush { get; set; } = null!;
    /// <summary>The window's memory of the resets it played, shared by every bar it creates (see UsageMeter.ResetHost).</summary>
    public ResetHostState? ResetHost { get; set; }
    /// <summary>Identifies each bar across rebuilds, so a reset the window already played is not played again.</summary>
    public string SessionResetKey => Name + "|first";
    public string WeeklyResetKey => Name + "|second";
    public string ToolTip { get; set; } = string.Empty;
    /// <summary>Opacity of the bars and numbers: lower while the provider's usage reading is old (see UsageStaleness).</summary>
    public double NumbersOpacity { get; set; } = 1;
    public GridLength LogoColumn { get; set; }
    public GridLength SessionLabelColumn { get; set; }
    public GridLength WeeklyLabelColumn { get; set; }
    /// <summary>Always wide enough for "100%", so the window never resizes with the digits.</summary>
    public GridLength NumberColumn { get; set; }
    public double RowHeight { get; set; }
    /// <summary>The reset stamps the bars may show (null while a reset is held back until the window is on screen again).</summary>
    [UpdateLast] public DateTime? SessionResetStamp { get; set; }
    [UpdateLast] public DateTime? WeeklyResetStamp { get; set; }

    protected override int UpdateFromCore(InPlaceRow next)
    {
        var other = (MiniRow)next;
        var changed = 0;
        void Set<T>(T now, T then, Action<T> assign, string name)
        {
            if (EqualityComparer<T>.Default.Equals(now, then)) return;
            assign(then);
            changed++;
            RaisePropertyChanged(name);
        }
        Set(Name, other.Name, v => Name = v, nameof(Name));
        if (AccountLabel != other.AccountLabel)
        {
            Set(AccountLabel, other.AccountLabel, v => AccountLabel = v, nameof(AccountLabel));
            RaisePropertyChanged(nameof(AccountVisibility));
        }
        Set(StatusBrush, other.StatusBrush, v => StatusBrush = v, nameof(StatusBrush));
        Set(IncidentVisibility, other.IncidentVisibility, v => IncidentVisibility = v, nameof(IncidentVisibility));
        Set(StatusDescription, other.StatusDescription, v => StatusDescription = v, nameof(StatusDescription));
        Set(SessionLabel, other.SessionLabel, v => SessionLabel = v, nameof(SessionLabel));
        Set(WeeklyLabel, other.WeeklyLabel, v => WeeklyLabel = v, nameof(WeeklyLabel));
        Set(SessionLine, other.SessionLine, v => SessionLine = v, nameof(SessionLine));
        Set(WeeklyLine, other.WeeklyLine, v => WeeklyLine = v, nameof(WeeklyLine));
        Set(SessionWindow, other.SessionWindow, v => SessionWindow = v, nameof(SessionWindow));
        Set(WeeklyWindow, other.WeeklyWindow, v => WeeklyWindow = v, nameof(WeeklyWindow));
        Set(SessionBrush, other.SessionBrush, v => SessionBrush = v, nameof(SessionBrush));
        Set(WeeklyBrush, other.WeeklyBrush, v => WeeklyBrush = v, nameof(WeeklyBrush));
        Set(ResetHost, other.ResetHost, v => ResetHost = v, nameof(ResetHost));
        Set(ToolTip, other.ToolTip, v => ToolTip = v, nameof(ToolTip));
        Set(NumbersOpacity, other.NumbersOpacity, v => NumbersOpacity = v, nameof(NumbersOpacity));
        Set(LogoColumn, other.LogoColumn, v => LogoColumn = v, nameof(LogoColumn));
        Set(SessionLabelColumn, other.SessionLabelColumn, v => SessionLabelColumn = v, nameof(SessionLabelColumn));
        Set(WeeklyLabelColumn, other.WeeklyLabelColumn, v => WeeklyLabelColumn = v, nameof(WeeklyLabelColumn));
        Set(NumberColumn, other.NumberColumn, v => NumberColumn = v, nameof(NumberColumn));
        Set(RowHeight, other.RowHeight, v => RowHeight = v, nameof(RowHeight));
        // [UpdateLast]: the stamps start the reset animation, which needs the windows above
        Set(SessionResetStamp, other.SessionResetStamp, v => SessionResetStamp = v, nameof(SessionResetStamp));
        Set(WeeklyResetStamp, other.WeeklyResetStamp, v => WeeklyResetStamp = v, nameof(WeeklyResetStamp));
        return changed;
    }

    /// <summary>One row's content; the window adds its column widths, which depend on all of its rows.</summary>
    public static T From<T>(UsageData data, bool isLight, DateTime nowUtc, ResetHostState resetHost, Func<string, DateTime?, DateTime?> resetStamp,
        Geometry? icon = null) where T : MiniRow, new()
    {
        var bars = WidgetBarSelector.Pick(data);
        var first = bars.ElementAtOrDefault(0);
        var second = bars.ElementAtOrDefault(1);
        var firstLine = WidgetBarSelector.Line(data, first, nowUtc);
        var secondLine = WidgetBarSelector.Line(data, second, nowUtc);
        var name = ProviderIcons.GetDisplayName(data);
        // Old numbers (a refresh failed, the sign-in expired) stay visible but look secondary, and the tooltip says how old
        var stale = UsageStaleness.Caption(data, nowUtc);
        return new T
        {
            Name = name, AccountLabel = data.AccountLabel ?? string.Empty,
            Icon = icon ?? ProviderIcons.GetGeometry(data.Provider),
            StatusBrush = Controls.ProviderStatusVisuals.Brush(data.ServiceStatus),
            IncidentVisibility = ProviderStatusPresentation.IsIncident(data.ServiceStatus) ? Visibility.Visible : Visibility.Collapsed,
            StatusDescription = StatusDetailCaption.Tooltip(data.ServiceStatus, nowUtc),
            SessionLabel = first?.Label ?? string.Empty, WeeklyLabel = second?.Label ?? string.Empty,
            SessionLine = firstLine, WeeklyLine = secondLine,
            SessionWindow = first?.Window, WeeklyWindow = second?.Window,
            SessionBrush = Number(firstLine, isLight), WeeklyBrush = Number(secondLine, isLight),
            ResetHost = resetHost,
            SessionResetStamp = resetStamp(data.Provider + "|first", first?.Window.ResetDetectedAtUtc),
            WeeklyResetStamp = resetStamp(data.Provider + "|second", second?.Window.ResetDetectedAtUtc),
            ToolTip = string.Join('\n', new[] { name, Cell(first, firstLine), Cell(second, secondLine), stale }.Where(t => t.Length > 0)),
            NumbersOpacity = stale.Length > 0 ? Views.DashboardFormat.OldNumbersOpacity : 1
        };

        static string Cell(WidgetBar? bar, WindowLine line) => bar == null ? string.Empty : $"{bar.Title}: {line.Percent}";
    }

    // The widgets follow the taskbar's theme, which can differ from the app's, so the plain colours are picked here
    private static readonly SolidColorBrush LightText = new(Windows.UI.Color.FromArgb(255, 32, 32, 32));
    private static readonly SolidColorBrush DarkText = new(Windows.UI.Color.FromArgb(255, 240, 240, 240));

    private static Brush Number(WindowLine line, bool isLight) => UsageThresholds.Level(line.UsedPercent, line.RunsOut) is > 0 and var level
        ? Controls.BarColours.Used(WindowAccent.None, level) : isLight ? LightText : DarkText;
}
