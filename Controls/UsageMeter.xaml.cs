using AgentsWinBar.Helpers;
using AgentsWinBar.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Controls;

/// <summary>
/// A meter control for displaying usage percentage, with an optional underlying bar showing how much of
/// the usage window's time has passed (visible when usage is behind schedule: plenty to spare), a marker
/// line at the same position that appears only when usage is ahead of schedule (using it too fast). The end of
/// the bar is the reset: a grey mark shows where the usage will be by then (<see cref="ForecastPercent"/>), and when it
/// runs out first the track changes from then on (<see cref="LimitPercent"/>). The colours come from <see cref="BarColours"/>.
/// </summary>
public sealed partial class UsageMeter : UserControl
{
    public static readonly DependencyProperty PercentProperty =
        DependencyProperty.Register(
            nameof(Percent),
            typeof(double),
            typeof(UsageMeter),
            new PropertyMetadata(0.0, OnPercentChanged));

    /// <summary>
    /// How much of the usage window's time has elapsed (0-100). A negative value means unknown (layer hidden).
    /// </summary>
    public static readonly DependencyProperty TimePercentProperty =
        DependencyProperty.Register(
            nameof(TimePercent),
            typeof(double),
            typeof(UsageMeter),
            new PropertyMetadata(-1.0, OnPercentChanged));

    public double TimePercent
    {
        get => (double)GetValue(TimePercentProperty);
        set => SetValue(TimePercentProperty, value);
    }

    /// <summary>
    /// The bar's tooltip: its facts in full, one a line (<see cref="WindowLine.BarTip"/>).
    /// </summary>
    public static readonly DependencyProperty TipProperty =
        DependencyProperty.Register(
            nameof(Tip),
            typeof(string),
            typeof(UsageMeter),
            new PropertyMetadata(string.Empty, OnPercentChanged));

    public string Tip
    {
        get => (string)GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    /// <summary>The window's own colour, for one that keeps it whatever is used (Fable, External).</summary>
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent),
        typeof(WindowAccent), typeof(UsageMeter), new PropertyMetadata(WindowAccent.None, OnPercentChanged));

    public WindowAccent Accent
    {
        get => (WindowAccent)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>Amber and red replace the window's own colour too, as the taskbar strip and the overlay have no words to say the state.</summary>
    public static readonly DependencyProperty StateFirstProperty = DependencyProperty.Register(nameof(StateFirst),
        typeof(bool), typeof(UsageMeter), new PropertyMetadata(false, OnPercentChanged));

    public bool StateFirst
    {
        get => (bool)GetValue(StateFirstProperty);
        set => SetValue(StateFirstProperty, value);
    }

    /// <summary>Where the usage will be at the reset at this pace, Negative (the default) hides the mark, and so does a <see cref="LimitPercent"/>.</summary>
    public static readonly DependencyProperty ForecastPercentProperty = DependencyProperty.Register(nameof(ForecastPercent),
        typeof(double), typeof(UsageMeter), new PropertyMetadata(-1.0, OnPercentChanged));

    public double ForecastPercent
    {
        get => (double)GetValue(ForecastPercentProperty);
        set => SetValue(ForecastPercentProperty, value);
    }

    /// <summary>When the limit comes, as a share of the window's time (<see cref="WindowLine.LimitPercent"/>). Negative (the default) when it does not come before the reset.</summary>
    public static readonly DependencyProperty LimitPercentProperty = DependencyProperty.Register(nameof(LimitPercent),
        typeof(double), typeof(UsageMeter), new PropertyMetadata(-1.0, OnPercentChanged));

    public double LimitPercent
    {
        get => (double)GetValue(LimitPercentProperty);
        set => SetValue(LimitPercentProperty, value);
    }

    /// <summary>Everything the bar draws of one window's line.</summary>
    public void Show(WindowLine line)
    {
        // The tooltip and the colour first: each property redraws only what changed
        Tip = line.BarTip;
        Accent = line.Accent;
        Percent = line.UsedPercent;
        TimePercent = line.TimePercent;
        ForecastPercent = line.ForecastPercent;
        LimitPercent = line.LimitPercent;
    }

    public double Percent
    {
        get => (double)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    /// <summary>
    /// When a reset of this bar's usage window was detected (UTC). A new value that is recent (see
    /// <see cref="BarResetAnimationPolicy"/>) plays the reset animation once; old, unchanged or null values and
    /// unloaded/hidden bars do nothing.
    /// </summary>
    public static readonly DependencyProperty ResetDetectedAtUtcProperty =
        DependencyProperty.Register(
            nameof(ResetDetectedAtUtc),
            typeof(DateTime?),
            typeof(UsageMeter),
            new PropertyMetadata(null, OnResetDetectedAtUtcChanged));

    public DateTime? ResetDetectedAtUtc
    {
        get => (DateTime?)GetValue(ResetDetectedAtUtcProperty);
        set => SetValue(ResetDetectedAtUtcProperty, value);
    }

    /// <summary>
    /// The used percent just before the reset in <see cref="ResetDetectedAtUtc"/>. Set it BEFORE the timestamp: it is the
    /// source of the old fill the animation turns green. Null falls back to this meter's own memory of its previous fill.
    /// </summary>
    public static readonly DependencyProperty ResetFromPercentProperty =
        DependencyProperty.Register(
            nameof(ResetFromPercent),
            typeof(double?),
            typeof(UsageMeter),
            new PropertyMetadata(null));

    public double? ResetFromPercent
    {
        get => (double?)GetValue(ResetFromPercentProperty);
        set => SetValue(ResetFromPercentProperty, value);
    }

    /// <summary>
    /// Identifies this bar in a window that recreates its bars (the taskbar strip and the overlay): a reset the window has
    /// already played for this key is not played again by the recreated bar. Null (the default) keeps the bar's own memory only.
    /// </summary>
    public static readonly DependencyProperty ResetKeyProperty =
        DependencyProperty.Register(nameof(ResetKey), typeof(string), typeof(UsageMeter), new PropertyMetadata(null));

    public string? ResetKey
    {
        get => (string?)GetValue(ResetKeyProperty);
        set => SetValue(ResetKeyProperty, value);
    }

    /// <summary>
    /// What the window that recreates its bars remembers about reset animations (see <see cref="ResetKey"/>). The window owns
    /// it and hands it to every bar it creates; a lookup through <c>XamlRoot</c> would not do, because that projected object
    /// is recreated after a garbage collection and the memory would be lost with it. Set it BEFORE the timestamp; null
    /// (the default) keeps the bar's own memory only.
    /// </summary>
    public static readonly DependencyProperty ResetHostProperty =
        DependencyProperty.Register(nameof(ResetHost), typeof(ResetHostState), typeof(UsageMeter), new PropertyMetadata(null));

    public ResetHostState? ResetHost
    {
        get => (ResetHostState?)GetValue(ResetHostProperty);
        set => SetValue(ResetHostProperty, value);
    }

    private BarResetAnimation? _resetAnimation;
    private IDisposable? _resumedSubscription;
    private bool _disposed;
    private double _fillWidth;
    private double _previousFillWidth;
    private Brush? _previousFillBrush;

    public UsageMeter()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Unloaded += OnUnloaded;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        _resumedSubscription?.Dispose();
        _resumedSubscription = ResetAnimationVisibility.Shared.SubscribeResumed(this, static meter => meter.OnScreenVisibleAgain());
        PlayPendingReset();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _resumedSubscription?.Dispose();
        _resumedSubscription = null;
        _resetAnimation?.Stop();
    }

    /// <summary>Detaches event subscriptions, stops any active reset animation, and releases brushes when the host window closes.</summary>
    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        SizeChanged -= OnSizeChanged;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        _resumedSubscription?.Dispose();
        _resumedSubscription = null;
        _resetAnimation?.Dispose();
        _resetAnimation = null;
        _previousFillBrush = null;
        UsageBar.Fill = null;
        TimeBar.Fill = null;
        BackgroundRect.Fill = null;
        TimeMarker.Fill = null;
        ToolTipService.SetToolTip(this, null);
        DataContext = null;
    }

    // A reset detected while the session was locked waits here; the session coming back plays it once
    private void OnScreenVisibleAgain()
    {
        if (_disposed) return;
        DispatcherQueue?.TryEnqueue(() => { if (!_disposed) PlayPendingReset(); });
    }

    // The last timestamp this bar played, so a persistent bar that is re-loaded (page navigation) never replays it
    private DateTime? _playedResetAt;

    private static void OnResetDetectedAtUtcChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UsageMeter meter) return;
        meter.TryPlayReset((DateTime?)e.NewValue, (DateTime?)e.OldValue);
    }

    // Bars in rebuilt row templates get their timestamp before they are loaded, so a fresh one waits for Loaded / first size
    private void PlayPendingReset()
    {
        if (ResetDetectedAtUtc is { } value && value != _playedResetAt) TryPlayReset(value, null);
    }

    private void TryPlayReset(DateTime? newValue, DateTime? oldValue)
    {
        if (_disposed) return;
        // Nothing plays on a locked screen: it would be missed. The reset is remembered (see MainViewModel) and plays on return.
        var shown = IsLoaded && Visibility == Visibility.Visible && ActualWidth > 0 && !SessionStateNative.IsCurrentSessionLocked();
        var visibleSince = newValue is { } stamp ? ResetAnimationVisibility.Shared.VisibleSince(stamp) : null;
        if (!BarResetAnimationPolicy.ShouldPlay(newValue, oldValue, DateTime.UtcNow, BarResetAnimation.AnimationsEnabled, shown, BarResetAnimation.PlaybackEnabled, visibleSince)) return;
        _playedResetAt = newValue;
        // A window that rebuilds its bars gives each a new instance: the window remembers what it already played
        if (ResetKey is { } key && newValue is { } playedAt && ResetHost is { } host && !host.TryMarkPlayed(key, playedAt)) return;
        PlayResetAnimation();
    }

    private void PlayResetAnimation()
    {
        try
        {
            _resetAnimation ??= new BarResetAnimation(this, ResetLayer, ResetGhost, ResetGhostGreen, ResetGlow);
            // The usage may already have dropped to empty before this timestamp arrived, so fall back to the previous fill
            if (BarResetGhost.ColourPercent(ResetFromPercent) is { } fromPercent && BarResetGhost.Width(ActualWidth, ResetFromPercent) is { } fromWidth)
            {
                _resetAnimation.Play(BarColours.Used(Accent, UsageThresholds.Level(fromPercent), StateFirst), fromWidth, ResetHost);
                return;
            }

            var useCurrent = _fillWidth >= 1;
            _resetAnimation.Play(useCurrent ? UsageBar.Fill : _previousFillBrush, useCurrent ? _fillWidth : _previousFillWidth, ResetHost);
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<UsageMeter>>().LogError(ex, "Usage meter reset animation failed");
        }
    }

    private static void OnPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UsageMeter meter)
        {
            meter.UpdateBar();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        try
        {
            UpdateBar();
            PlayPendingReset();
        }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<UsageMeter>>().LogError(ex, "Usage meter size update failed"); }
    }

    private (double Percent, double Time, double Forecast, double Limit, WindowAccent Accent, bool StateFirst, string Tip, double Width)? _lastUpdate;
    private string? _tooltip;
    private double _appliedTimeWidth = double.NaN;
    private double _appliedMarkerX = double.NaN;
    private double _appliedActualWidth = double.NaN;

    private void SetTooltip(string? text)
    {
        if (_tooltip == text) return;
        _tooltip = text;
        ToolTipService.SetToolTip(this, text);
    }

    private void UpdateBar()
    {
        if (_disposed) return;
        var signature = (Percent, TimePercent, ForecastPercent, LimitPercent, Accent, StateFirst, Tip, ActualWidth);
        if (_lastUpdate == signature) return;
        _lastUpdate = signature;
        var visualPercent = DashboardValues.Percent(Percent);
        var honestPercent = double.IsFinite(Percent) ? Math.Max(0, Percent) : 0;
        var widthChanged = !ActualWidth.Equals(_appliedActualWidth);
        _appliedActualWidth = ActualWidth;

        var newFill = PlaceLockedEnd(ActualWidth * (visualPercent / 100.0));
        if (Math.Abs(newFill - _fillWidth) > 0.5)
        {
            _previousFillWidth = _fillWidth;
            _previousFillBrush = UsageBar.Fill;
        }
        _fillWidth = newFill;
        if (!UsageBar.Width.Equals(newFill)) UsageBar.Width = newFill;
        var barBrush = BarColours.Used(Accent, UsageThresholds.Level(honestPercent), StateFirst);
        if (!ReferenceEquals(UsageBar.Fill, barBrush)) UsageBar.Fill = barBrush;
        SetTooltip(string.IsNullOrEmpty(Tip) ? null : Tip);

        PlaceForecast();

        if (!double.IsFinite(TimePercent) || TimePercent < 0)
        {
            if (TimeBar.Visibility != Visibility.Collapsed) TimeBar.Visibility = Visibility.Collapsed;
            if (TimeMarker.Visibility != Visibility.Collapsed) TimeMarker.Visibility = Visibility.Collapsed;
            _appliedTimeWidth = double.NaN;
            _appliedMarkerX = double.NaN;
            return;
        }

        var time = Math.Clamp(TimePercent, 0, 100);
        if (TimeBar.Visibility != Visibility.Visible) TimeBar.Visibility = Visibility.Visible;
        var timeWidth = ActualWidth * (time / 100.0);
        if (widthChanged || double.IsNaN(_appliedTimeWidth) || time <= 0 || time >= 100 ||
            Math.Abs(timeWidth - _appliedTimeWidth) >= 0.25)
        {
            _appliedTimeWidth = timeWidth;
            if (!TimeBar.Width.Equals(timeWidth)) TimeBar.Width = timeWidth;
        }
        var timeBrush = BarColours.Time(Accent);
        if (!ReferenceEquals(TimeBar.Fill, timeBrush)) TimeBar.Fill = timeBrush;

        // The marker only appears when usage is outpacing the schedule (the blue has run past the time
        // position, so the violet layer is hidden). Otherwise the violet layer already shows the headroom.
        // Keep it fully inside the bar, even at 0% and 100%.
        var markerVis = honestPercent > time && ActualWidth > TimeMarker.Width ? Visibility.Visible : Visibility.Collapsed;
        if (TimeMarker.Visibility != markerVis) TimeMarker.Visibility = markerVis;
        if (markerVis == Visibility.Visible)
        {
            var markerX = Math.Clamp(ActualWidth * (time / 100.0) - TimeMarker.Width / 2, 0, Math.Max(0, ActualWidth - TimeMarker.Width));
            if (widthChanged || double.IsNaN(_appliedMarkerX) || Math.Abs(markerX - _appliedMarkerX) >= 0.25)
            {
                _appliedMarkerX = markerX;
                var markerMargin = new Thickness(markerX, 0, 0, 0);
                if (TimeMarker.Margin != markerMargin) TimeMarker.Margin = markerMargin;
            }
        }
        else
        {
            _appliedMarkerX = double.NaN;
        }
    }

    /// <summary>Centres the forecast's mark on its percent, whole inside the bar's length.</summary>
    private void PlaceForecast()
    {
        var shown = double.IsFinite(ForecastPercent) && ForecastPercent >= 0 && !(LimitPercent >= 0) && ActualWidth > MinMarkedWidth;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (ForecastMark.Visibility != visibility) ForecastMark.Visibility = visibility;
        if (!shown) return;
        var x = Math.Clamp(ActualWidth * Math.Min(ForecastPercent, 100) / 100 - ForecastMark.Width / 2, 0, ActualWidth - ForecastMark.Width);
        if (Math.Abs(ForecastMark.Margin.Left - x) >= 0.25) ForecastMark.Margin = new Thickness(x, 0, 0, 0);
    }

    /// <summary>How the time locked out is drawn.</summary>
    private enum LockedEndLook
    {
        /// <summary>The last stretch of the track in a faint red.</summary>
        Quieter,

        /// <summary>No colour: the track ends at the limit, and a hairline of its grey goes on to the reset.</summary>
        Quietest,

        /// <summary>The track ends at the limit, and after a gap a lower line in the same faint red goes on to the reset.</summary>
        Tinted
    }

    private static readonly LockedEndLook LockedLook = LockedEndLook.Tinted;

    private const double MinMarkedWidth = 24, MinLockedWidth = 8, LockedGap = 2, LockedLineHeight = 0.75;

    /// <summary>
    /// Marks the time locked out, from the limit to the reset (<see cref="LockedLook"/>); the fill lies over it.
    /// Returns the length of the fill, which only a nearly full bar gives up a little of, so the end can always be seen.
    /// </summary>
    private double PlaceLockedEnd(double fill)
    {
        var shown = LimitPercent is >= 0 and < 100 && ActualWidth > MinMarkedWidth;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        FrameworkElement end = LockedLook switch
        {
            LockedEndLook.Quieter => LockedTint,
            LockedEndLook.Quietest => LockedHairline,
            _ => LockedLine
        };
        var endsTrack = LockedLook != LockedEndLook.Quieter;
        var gap = LockedLook == LockedEndLook.Tinted ? LockedGap : 0;
        if (end.Visibility != visibility) end.Visibility = visibility;
        if (shown) fill = Math.Min(fill, ActualWidth - MinLockedWidth - gap);
        var width = shown ? Math.Max(MinLockedWidth, ActualWidth * (100 - LimitPercent) / 100) : 0;
        // A line goes on from the end of the track, which is never before the end of the fill
        if (shown && endsTrack) width = Math.Min(width, ActualWidth - fill - gap);
        if (shown && !(Math.Abs(end.Width - width) < 0.25)) end.Width = width;
        if (shown && end == LockedLine && LockedLine.Height != ActualHeight * LockedLineHeight) LockedLine.Height = ActualHeight * LockedLineHeight;
        var cut = shown && endsTrack ? width + gap : 0;
        if (Math.Abs(BackgroundRect.Margin.Right - cut) >= 0.25) BackgroundRect.Margin = new Thickness(0, 0, cut, 0);
        return fill;
    }
}
