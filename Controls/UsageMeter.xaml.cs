using AgentsWinBar.Helpers;
using AgentsWinBar.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentsWinBar.Controls;

/// <summary>
/// A usage bar in two layers of one hue: solid is what is used now, pale is what this pace adds by the reset
/// (<see cref="ForecastPercent"/>). The colour comes from <see cref="BarColours"/>.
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
    /// The bar's tooltip: its facts in full, one a line (<see cref="WindowLine.Tip"/>).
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

    /// <summary>Where the usage will be at the reset at this pace, 100 when it runs out before that. Negative means no forecast.</summary>
    public static readonly DependencyProperty ForecastPercentProperty = DependencyProperty.Register(nameof(ForecastPercent),
        typeof(double), typeof(UsageMeter), new PropertyMetadata(-1.0, OnPercentChanged));

    public double ForecastPercent
    {
        get => (double)GetValue(ForecastPercentProperty);
        set => SetValue(ForecastPercentProperty, value);
    }

    /// <summary>The limit comes before the reset at this pace: the bar warns in amber whatever is used so far.</summary>
    public static readonly DependencyProperty RunsOutProperty = DependencyProperty.Register(nameof(RunsOut),
        typeof(bool), typeof(UsageMeter), new PropertyMetadata(false, OnPercentChanged));

    public bool RunsOut
    {
        get => (bool)GetValue(RunsOutProperty);
        set => SetValue(RunsOutProperty, value);
    }

    /// <summary>Everything the bar draws of one window's line.</summary>
    public void Show(WindowLine line)
    {
        // The tooltip and the colour first: each property redraws only what changed
        Tip = line.Tip;
        Accent = line.Accent;
        RunsOut = line.RunsOut;
        Percent = line.UsedPercent;
        ForecastPercent = line.ForecastPercent;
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
        ForecastBar.Fill = null;
        BackgroundRect.Fill = null;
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
                _resetAnimation.Play(BarColours.Used(Accent, UsageThresholds.Level(fromPercent)), fromWidth, ResetHost);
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

    private (double Percent, double Forecast, bool RunsOut, WindowAccent Accent, string Tip, double Width)? _lastUpdate;
    private string? _tooltip;

    private void SetTooltip(string? text)
    {
        if (_tooltip == text) return;
        _tooltip = text;
        ToolTipService.SetToolTip(this, text);
    }

    private void UpdateBar()
    {
        if (_disposed) return;
        var signature = (Percent, ForecastPercent, RunsOut, Accent, Tip, ActualWidth);
        if (_lastUpdate == signature) return;
        _lastUpdate = signature;
        var visualPercent = DashboardValues.Percent(Percent);
        var honestPercent = double.IsFinite(Percent) ? Math.Max(0, Percent) : 0;

        var newFill = ActualWidth * (visualPercent / 100.0);
        if (Math.Abs(newFill - _fillWidth) > 0.5)
        {
            _previousFillWidth = _fillWidth;
            _previousFillBrush = UsageBar.Fill;
        }
        _fillWidth = newFill;
        if (!UsageBar.Width.Equals(newFill)) UsageBar.Width = newFill;
        var level = UsageThresholds.Level(honestPercent, RunsOut);
        var barBrush = BarColours.Used(Accent, level);
        if (!ReferenceEquals(UsageBar.Fill, barBrush)) UsageBar.Fill = barBrush;
        SetTooltip(string.IsNullOrEmpty(Tip) ? null : Tip);

        // Under a point of forecast is under a pixel of colour on every bar
        var forecast = double.IsFinite(ForecastPercent) ? Math.Min(ForecastPercent, 100) : -1;
        var shown = forecast - honestPercent >= 1;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (ForecastBar.Visibility != visibility) ForecastBar.Visibility = visibility;
        if (!shown) return;
        var width = ActualWidth * forecast / 100;
        if (double.IsNaN(ForecastBar.Width) || Math.Abs(ForecastBar.Width - width) >= 0.25) ForecastBar.Width = width;
        var forecastBrush = BarColours.Forecast(Accent, level);
        if (!ReferenceEquals(ForecastBar.Fill, forecastBrush)) ForecastBar.Fill = forecastBrush;
    }
}
