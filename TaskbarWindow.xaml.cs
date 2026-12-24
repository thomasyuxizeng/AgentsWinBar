using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace AgentsWinBar;

/// <summary>
/// One provider in the taskbar strip.
/// </summary>
public sealed class TaskbarItem : MiniRow;

/// <summary>
/// Root grid of <see cref="TaskbarWindow"/> exposing UI Automation <see cref="IInvokeProvider"/>
/// so UI automation callers can toggle the flyout directly.
/// </summary>
public sealed class TaskbarStripGrid : Microsoft.UI.Xaml.Controls.Grid
{
    public event EventHandler? AutomationInvoked;

    protected override AutomationPeer OnCreateAutomationPeer() => new TaskbarStripAutomationPeer(this);

    private sealed class TaskbarStripAutomationPeer(TaskbarStripGrid owner)
        : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

        protected override object? GetPatternCore(PatternInterface patternInterface)
            => patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

        public void Invoke()
        {
            try
            {
                if (Owner is TaskbarStripGrid grid)
                {
                    grid.AutomationInvoked?.Invoke(grid, EventArgs.Empty);
                }
            }
            catch
            {
            }
        }
    }
}

/// <summary>
/// Compact usage strip shown on the taskbar, at its left end or just left of the system tray (see
/// <see cref="TaskbarPlacement"/>). Never takes focus; click opens the flyout, right-click for the menu.
/// </summary>
public sealed partial class TaskbarWindow : Window
{
    // Item = 16 logo + 8 gap + a measured name + 6 gap + 32 bar + 6 gap + about 28 number (the number column is always as wide as
    // "100%", so the strip never changes width with the digits); strip = 18 padding per side, no border.
    // These give a lower bound only: Reposition() grows the strip to the measured content if needed.
    // The strip sits flush: full taskbar height, starting at the taskbar's left edge or ending just before the tray.
    /// <summary>The logo set the strip's icons were built with; a change rebuilds them.</summary>
    private bool _iconsClassic;
    private const double ClipSlackDip = 2;
    private const double ItemFixedDip = 8 + 6 + 32 + 6;   // beside the measured columns: the gaps and the bar
    private const double ItemSpacingDip = 24;
    private const double SidePaddingDip = 18;
    private const double HorizontalPaddingDip = 2 * SidePaddingDip;
    private const double OverhangDip = 12;   // how far the left end is pushed off-screen to hide its rounded corners
    private const double FallbackHeightDip = 48;
    private const double TopLineDip = 1;   // the thin line along the taskbar's top edge
    private static readonly TimeSpan ActiveTick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HiddenTick = TimeSpan.FromSeconds(5);   // hidden for a fullscreen app
    private static readonly TimeSpan LockedTick = TimeSpan.FromSeconds(30);   // locked screen: only watch for the unlock
    // The lock screen covers the strip, so noticing a lock a few ticks late changes nothing visible; the Locked event and
    // the foreground watcher still react at once, and the reset gate asks for the lock state itself
    private const int LockPollEveryTicks = 5;
    // The taskbar position is re-read when Windows reports a change (TaskbarChangeWatcher), on a foreground change and,
    // as a fallback, every 15 ticks (about 30 s)
    private const int TaskbarPollEveryTicks = 15;

    private readonly MainViewModel _viewModel;
    private readonly ISessionStateSource _sessionState;
    private readonly IntPtr _hwnd;
    private readonly object _timerLock = new();
    private readonly object _stateLock = new();
    private System.Threading.Timer? _pollTimer;
    private bool _pollEnabled;
    private int _pollBusy;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _loggedPollFailures = new();
    private int _tickCount;
    private int _lockPollCount;
    private TaskbarChangeWatcher? _taskbarChangeWatcher;
    private volatile bool _taskbarWatcherActive;
    private volatile bool _taskbarBoundsStale = true;
    private (int Left, int Top, int Right, int Bottom, WindowZOrder.TaskbarEdge Edge)? _taskbarBounds;
    private bool _roundedCorners;
    private static readonly int WindowsBuild = Environment.OSVersion.Version.Build;
    // Start button and tray rectangles for the placement; read on the UI thread and by the poll's cheap check
    private readonly WindowZOrder.TaskbarParts _taskbarParts = new();
    private volatile string _position = TaskbarDisplayPositions.Auto;
    // TaskbarAl is a registry read: only when the taskbar or the settings change, never on a plain tick
    private volatile bool _taskbarAlignmentStale = true;
    private int? _taskbarAlignment;
    // True while the placement depends on the Start and tray rectangles (bottom taskbar, position not "left")
    private volatile bool _watchTaskbarParts;
    private string? _lastPosition;
    private int? _lastTaskbarAlignment;
    private ScreenRect? _lastStartRect;   // with _lastTrayRect: under _stateLock (the poll thread compares them)
    private ScreenRect? _lastTrayRect;
    private volatile bool _hiddenForFullscreen;
    private volatile bool _wasLocked;
    private bool _shown;
    private volatile bool _closed;
    private readonly IDisplayStateSource _displayState;
    private readonly ResetPlaybackGate _resetGate = new();
    // Owned here and handed to every bar a rebuild creates: which resets already played and whether one is playing now
    private readonly ResetHostState _resetHost = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rebuildHold;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _releaseTimer;
    private WindowZOrder.ForegroundWatcher? _foregroundWatcher;
    private DesktopAcrylicController? _acrylicController;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private string? _lastSignature;
    private readonly CoalescedAction _rebuild;
    private string? _lastRepositionSignature;
    private double _lastScale;
    private (int, int, int, int, WindowZOrder.TaskbarEdge)? _lastTaskbarBounds;
    private RectInt32 _lastScreenBounds;
    private RectInt32 _lastTarget;
    private bool _hasTarget;

    public ObservableCollection<TaskbarItem> Items { get; } = [];

    /// <summary>
    /// Raised when the user clicks the strip or picks "Open details".
    /// </summary>
    public event EventHandler? OpenDetailsRequested;

    /// <summary>
    /// Raised when the user picks "Open dashboard".
    /// </summary>
    public event EventHandler? OpenDashboardRequested;

    /// <summary>
    /// Raised when the user picks "Hide taskbar display".
    /// </summary>
    public event EventHandler? HideRequested;

    public TaskbarWindow()
    {
        InitializeComponent();

        _viewModel = App.Services.GetRequiredService<MainViewModel>();
        _sessionState = App.Services.GetRequiredService<ISessionStateSource>();
        _displayState = App.Services.GetRequiredService<IDisplayStateSource>();
        _hwnd = WindowNative.GetWindowHandle(this);
        _position = TaskbarDisplayPositions.Normalize(
            App.Services.GetRequiredService<ISettingsService>().Settings.TaskbarDisplayPosition);

        ConfigureWindow();
        SetupAcrylicBackdrop();

        _rebuild = new(run => DispatcherQueue.TryEnqueue(() => run()), Rebuild);
        _viewModel.Providers.CollectionChanged += OnProvidersChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RootGrid.ActualThemeChanged += (_, _) => Rebuild();
        RootGrid.AutomationInvoked += OnStripAutomationInvoked;
        _sessionState.Locked += OnSessionLocked;
        _sessionState.Unlocked += OnSessionUnlocked;
        _sessionState.Resumed += OnSessionUnlocked;
        _displayState.Changed += OnDisplayStateChanged;
        Rebuild();

        App.Windows.Add(this);
        App.ApplyTheme();
        Closed += OnClosed;
    }

    /// <summary>
    /// Shows the strip without stealing focus.
    /// </summary>
    public void ShowStrip()
    {
        // WinUI only renders content after the first Activate(); hand the foreground straight back.
        var previousForeground = WindowZOrder.GetForeground();
        Activate();
        WindowZOrder.MakeNonActivatingToolWindow(_hwnd);
        WindowZOrder.RemoveSystemBorder(_hwnd);
        WindowZOrder.RestoreForeground(previousForeground);

        _taskbarChangeWatcher ??= new TaskbarChangeWatcher(_hwnd, () =>
        {
            // A setting change (the taskbar alignment included) or a moved taskbar: re-read both
            _taskbarBoundsStale = true;
            _taskbarAlignmentStale = true;
        });
        _taskbarWatcherActive = _taskbarChangeWatcher.IsActive;
        _taskbarBoundsStale = true;
        _taskbarAlignmentStale = true;
        Reposition();
        WindowZOrder.AssertTopmost(_hwnd);

        _foregroundWatcher ??= new WindowZOrder.ForegroundWatcher(() =>
        {
            // Unlocking moves the foreground, which is the quickest way to notice it
            if (_wasLocked && !_sessionState.IsLocked)
            {
                ResumeAfterLock();
                return;
            }

            UpdateFullscreenVisibility();
            if (!_hiddenForFullscreen && !_sessionState.IsLocked && WindowZOrder.IsWindowVisible(_hwnd))
            {
                _taskbarBoundsStale = true;
                Reposition();
                WindowZOrder.AssertTopmostIfCovered(_hwnd);
            }
        });
        _shown = true;
        SyncResetGate();
        if (_sessionState.IsLocked)
        {
            _wasLocked = true;
            SetTickInterval(LockedTick);
        }
        else
        {
            SetTickInterval(ActiveTick);
        }
    }

    /// <summary>
    /// Applies the TaskbarDisplayPosition setting after Settings were saved, so the strip moves without a restart.
    /// Also re-reads the taskbar and its alignment, as any settings change may come with a changed taskbar.
    /// </summary>
    public void ApplyPositionSetting(string? position)
    {
        if (_closed) return;
        _position = TaskbarDisplayPositions.Normalize(position);
        _taskbarBoundsStale = true;
        _taskbarAlignmentStale = true;
        // Hidden or locked: the strip is placed again when it comes back
        if (!_shown || _wasLocked || _hiddenForFullscreen || !WindowZOrder.IsWindowVisible(_hwnd)) return;
        try { Reposition(); }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<TaskbarWindow>>().LogError(ex, "Taskbar position change failed"); }
    }

    /// <summary>
    /// Whether the user can see the strip right now. Until it is first shown it counts as on screen, so that a strip
    /// switched on late does not hold back (and later replay) resets that were already on the bars.
    /// </summary>
    private bool IsOnScreen() =>
        !_shown || (!_closed && WindowZOrder.IsWindowVisible(_hwnd) && !_hiddenForFullscreen && !_sessionState.IsLocked && _displayState.IsOn);

    /// <summary>
    /// Tells the reset gate whether the strip is on screen. Coming back with resets held releases them after the gate's
    /// delay, and the rebuild that follows hands them to the bars, which play the animation once.
    /// </summary>
    private void SyncResetGate()
    {
        if (_resetGate.SetOnScreen(IsOnScreen(), DateTime.UtcNow)) ScheduleReleaseRebuild();
    }

    /// <summary>Rebuilds the strip once the gate lets a held reset through, one delay after the strip came back.</summary>
    private void ScheduleReleaseRebuild()
    {
        if (_closed) return;
        if (_releaseTimer == null)
        {
            _releaseTimer = DispatcherQueue.CreateTimer();
            _releaseTimer.IsRepeating = false;
            _releaseTimer.Tick += (timer, _) =>
            {
                timer.Stop();
                try { if (!_closed) Rebuild(); }
                catch (Exception ex) { App.Services.GetRequiredService<ILogger<TaskbarWindow>>().LogError(ex, "Taskbar release rebuild failed"); }
            };
        }
        _releaseTimer.Interval = _resetGate.ReleaseDelay + TimeSpan.FromMilliseconds(50);
        _releaseTimer.Start();
    }

    private void OnDisplayStateChanged(object? sender, EventArgs e)
    {
        // Raised on a power-notification thread
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (_closed) return;
                if (_displayState.IsOn) ResumeAfterLock();
                else SyncResetGate();
            }
            catch (Exception ex) { App.Services.GetRequiredService<ILogger<TaskbarWindow>>().LogError(ex, "Taskbar display state change failed"); }
        });
    }

    private void SetTickInterval(TimeSpan interval)
    {
        if (_closed) return;
        lock (_timerLock)
        {
            if (_closed) return;
            _pollEnabled = true;
            _pollTimer ??= new System.Threading.Timer(OnPollTimerCallback, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _pollTimer.Change(interval, Timeout.InfiniteTimeSpan);
        }
    }

    private void ReschedulePoll(TimeSpan interval)
    {
        lock (_timerLock)
        {
            if (_closed || !_pollEnabled || _pollTimer == null) return;
            _pollTimer.Change(interval, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnPollTimerCallback(object? _)
    {
        if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;
        try
        {
            if (_closed) return;
            if (!WindowZOrder.IsWindowVisible(_hwnd) && !_hiddenForFullscreen)
            {
                lock (_timerLock) _pollEnabled = false;
                return;
            }

            var wasLocked = _wasLocked;
            var pollLock = wasLocked || (Interlocked.Increment(ref _lockPollCount) % LockPollEveryTicks == 0);
            if (pollLock && _sessionState.IsLocked)
            {
                if (!wasLocked)
                {
                    _wasLocked = true;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try { if (!_closed) SyncResetGate(); }
                        catch (Exception ex) { LogPollFailure(ex, "lock sync"); }
                    });
                }
                ReschedulePoll(LockedTick);
                return;
            }

            if (wasLocked)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { ResumeAfterLock(); }
                    catch (Exception ex) { LogPollFailure(ex, "resume after lock"); }
                });
                ReschedulePoll(ActiveTick);
                return;
            }

            var fullscreen = WindowZOrder.IsFullscreenAppActive();
            if (fullscreen != _hiddenForFullscreen)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { if (!_closed && !_sessionState.IsLocked) UpdateFullscreenVisibility(); }
                    catch (Exception ex) { LogPollFailure(ex, "fullscreen check"); }
                });
                ReschedulePoll(fullscreen ? HiddenTick : ActiveTick);
                return;
            }

            if (fullscreen)
            {
                ReschedulePoll(HiddenTick);
                return;
            }

            var tick = Interlocked.Increment(ref _tickCount);
            var timeTick = tick % 15 == 0;
            var pollTaskbar = tick % TaskbarPollEveryTicks == 0 || !_taskbarWatcherActive || _taskbarBoundsStale;

            var needsUiWork = timeTick || pollTaskbar;
            if (!needsUiWork)
            {
                double lastScale;
                RectInt32 lastTarget;
                bool hasTarget;
                lock (_stateLock)
                {
                    lastScale = _lastScale;
                    lastTarget = _lastTarget;
                    hasTarget = _hasTarget;
                }

                if (!hasTarget || WindowZOrder.GetScale(_hwnd) != lastScale ||
                    !WindowZOrder.TryGetWindowRect(_hwnd, out var rect) ||
                    rect.Left != lastTarget.X || rect.Top != lastTarget.Y ||
                    rect.Right - rect.Left != lastTarget.Width || rect.Bottom - rect.Top != lastTarget.Height)
                {
                    needsUiWork = true;
                }
                else if (_watchTaskbarParts && TaskbarPartsMoved())
                {
                    // The tray grew or shrank, or Start moved: place the strip again, with a fresh taskbar read
                    _taskbarBoundsStale = true;
                    needsUiWork = true;
                }
            }

            var needsRaise = !needsUiWork && WindowZOrder.NeedsRaise(_hwnd);
            if (needsUiWork || needsRaise)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { RunActiveMaintenance(timeTick, pollTaskbar); }
                    catch (Exception ex) { LogPollFailure(ex, "reposition"); }
                });
            }

            ReschedulePoll(ActiveTick);
        }
        catch (Exception ex)
        {
            LogPollFailure(ex, "poll");
            ReschedulePoll(ActiveTick);
        }
        finally { Volatile.Write(ref _pollBusy, 0); }
    }

    /// <summary>
    /// Two GetWindowRect calls on the poll thread: whether the Start button or the tray moved since the strip was placed.
    /// </summary>
    private bool TaskbarPartsMoved()
    {
        var (start, tray) = _taskbarParts.Read(lookUpMissing: false);
        lock (_stateLock)
        {
            return start != _lastStartRect || tray != _lastTrayRect;
        }
    }

    /// <summary>
    /// Release builds have no logging provider, so poll failures go to crash.log. The poll runs every 2 s: each step is
    /// recorded once per run, so a failure that repeats cannot fill the file.
    /// </summary>
    private void LogPollFailure(Exception ex, string step)
    {
        if (_loggedPollFailures.TryAdd(step, 0)) App.LogHandled($"Taskbar {step} failed", ex);
    }

    private void RunActiveMaintenance(bool timeTick, bool pollTaskbar)
    {
        if (_closed || _wasLocked || _hiddenForFullscreen || !WindowZOrder.IsWindowVisible(_hwnd)) return;
        if (timeTick)
        {
            Rebuild();
        }
        if (pollTaskbar)
        {
            _taskbarBoundsStale = true;
        }
        Reposition();
        WindowZOrder.AssertTopmostIfCovered(_hwnd);
    }

    /// <summary>
    /// Picks the strip's upkeep back up once the session is unlocked (or has resumed).
    /// </summary>
    private void ResumeAfterLock()
    {
        if (_closed || _sessionState.IsLocked) return;
        if (!_hiddenForFullscreen && !WindowZOrder.IsWindowVisible(_hwnd)) return;   // hidden on purpose; ShowStrip restarts the timer

        _wasLocked = false;
        UpdateFullscreenVisibility();
        if (_hiddenForFullscreen)
        {
            SetTickInterval(HiddenTick);
            return;
        }

        Interlocked.Exchange(ref _tickCount, 0);
        _taskbarBoundsStale = true;
        Rebuild();
        Reposition();
        WindowZOrder.AssertTopmost(_hwnd);
        SetTickInterval(ActiveTick);
    }

    /// <summary>
    /// Hides the strip while a fullscreen game, video or presentation is running, and brings it back after.
    /// </summary>
    private void UpdateFullscreenVisibility()
    {
        var fullscreen = WindowZOrder.IsFullscreenAppActive();
        if (fullscreen && !_hiddenForFullscreen)
        {
            _hiddenForFullscreen = true;
            AppWindow.Hide();
            SyncResetGate();
            // Keep a slow tick so the strip comes back when the fullscreen app ends without a foreground change
            SetTickInterval(HiddenTick);
        }
        else if (!fullscreen && _hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            AppWindow.Show(false);
            if (!_closed && !_sessionState.IsLocked)
            {
                Interlocked.Exchange(ref _tickCount, 0);
                _taskbarBoundsStale = true;
                Rebuild();
                Reposition();
                WindowZOrder.AssertTopmost(_hwnd);
                SetTickInterval(ActiveTick);
            }
        }
    }

    private void OnSessionLocked(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                bool enabled;
                lock (_timerLock) enabled = _pollEnabled;
                if (_closed || !enabled) return;
                _wasLocked = true;
                SyncResetGate();
                SetTickInterval(LockedTick);
            }
            catch (Exception ex) { LogPollFailure(ex, "lock"); }
        });
    }

    private void OnSessionUnlocked(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                ResumeAfterLock();
            }
            catch (Exception ex) { LogPollFailure(ex, "unlock"); }
        });
    }

    private void ConfigureWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        WindowZOrder.HideFromSwitchers(AppWindow, _hwnd);
        AppWindow.Title = "AgentsWinBar taskbar display";

        // Flush with the taskbar: square corners (no rounding) and, via the XAML, no border
        WindowZOrder.DisableRoundedCorners(_hwnd);
    }

    private void SetupAcrylicBackdrop()
    {
        if (!DesktopAcrylicController.IsSupported()) return;

        _acrylicController = new DesktopAcrylicController();

        // Never the active window, so force the "active" look.
        _backdropConfiguration = new SystemBackdropConfiguration { IsInputActive = true };
        UpdateBackdropTheme();

        _acrylicController.SetSystemBackdropConfiguration(_backdropConfiguration);
        _acrylicController.AddSystemBackdropTarget(
            WinRT.CastExtensions.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>(this));

        RootGrid.ActualThemeChanged += (_, _) => UpdateBackdropTheme();
    }

    private void UpdateBackdropTheme()
    {
        if (_backdropConfiguration == null) return;

        _backdropConfiguration.Theme = RootGrid.ActualTheme switch
        {
            ElementTheme.Light => SystemBackdropTheme.Light,
            ElementTheme.Dark => SystemBackdropTheme.Dark,
            _ => SystemBackdropTheme.Default
        };
    }

    private void OnProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _rebuild.Request();
    }

    /// <summary>The shown account's reading (or the choice of account) changed without touching Providers.</summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.StripReadings)) _rebuild.Request();
    }

    /// <summary>
    /// A rebuild updates or recreates the bars, which would cut a running reset animation short: while one of this window's bars
    /// plays, the rebuild waits until it is over (the bars it then creates do not replay it, see UsageMeter.ResetKey).
    /// </summary>
    private bool DeferRebuildWhileResetPlays()
    {
        var remaining = _resetHost.RemainingBusy(Environment.TickCount64);
        if (_closed || remaining <= TimeSpan.Zero) return false;

        if (_rebuildHold == null)
        {
            _rebuildHold = DispatcherQueue.CreateTimer();
            _rebuildHold.IsRepeating = false;
            _rebuildHold.Tick += (timer, _) =>
            {
                timer.Stop();
                try { if (!_closed) Rebuild(); }
                catch (Exception ex) { App.Services.GetRequiredService<ILogger<TaskbarWindow>>().LogError(ex, "Deferred taskbar rebuild failed"); }
            };
        }
        _rebuildHold.Interval = remaining + TimeSpan.FromMilliseconds(100);
        _rebuildHold.Start();
        return true;
    }

    private void Rebuild()
    {
        SyncResetGate();
        if (DeferRebuildWhileResetPlays()) return;
        var isLight = RootGrid.ActualTheme == ElementTheme.Light;
        var nowUtc = DateTime.UtcNow;
        // At most one account per provider: the one Settings picks for this display (main by default), none when set to None
        var providers = _viewModel.StripReadings.Select(a => a.Reading).ToList();
        Func<string, DateTime?, DateTime?> resetStamp = (bar, stamp) => _resetGate.Resolve(bar, stamp, nowUtc);
        var signature = WidgetSignature.Compute(providers, isLight, nowUtc, resetStamp);
        if (_lastSignature != null && _lastSignature == signature)
        {
            return;
        }
        _lastSignature = signature;

        // Always wide enough for "100%" (numbers are right-aligned), so a value reaching 100% or dropping back
        // after a reset does not change the strip's width
        var scale = WindowZOrder.GetScale(_hwnd);
        var numberColumn = new GridLength(Math.Ceiling(OverlayWindow.MeasureNumber("100%", scale)) + 1);

        var next = new List<TaskbarItem>(providers.Count);
        // Same providers in the same order: the bars on the strip are updated in place and keep their icons
        var names = providers.Select(ProviderIcons.GetDisplayName).ToList();
        // Icons are bound once (x:Bind OneTime): a logo switch in Settings recreates the rows instead
        var logosChanged = _iconsClassic != ProviderLogoPaths.Classic;
        _iconsClassic = ProviderLogoPaths.Classic;
        if (logosChanged) Items.Clear();
        var inPlace = names.Count > 0 && Items.Select(item => item.Name).SequenceEqual(names);
        foreach (var data in providers)
        {
            var item = MiniRow.From<TaskbarItem>(data, isLight, nowUtc, _resetHost, resetStamp, inPlace ? Items[next.Count].Icon : null);
            item.LogoColumn = new GridLength(OverlayWindow.LogoWidth(item, scale));
            item.SessionLabelColumn = new GridLength(Math.Ceiling(Math.Max(OverlayWindow.MeasureNumber(item.SessionLabel, scale), OverlayWindow.MeasureNumber(item.WeeklyLabel, scale))) + 1);
            item.NumberColumn = numberColumn;
            next.Add(item);
        }

        InPlaceRow.Apply(Items, next, item => item.Name);

        Reposition();
    }

    /// <summary>
    /// Places the strip over the taskbar, at its left end or just left of the system tray (see
    /// <see cref="TaskbarPlacement"/>), or at the screen's bottom-left if the taskbar isn't docked at the bottom.
    /// Only moves the window when something changed.
    /// </summary>
    private void Reposition()
    {
        var scale = WindowZOrder.GetScale(_hwnd);
        var lookUpParts = false;
        if (_taskbarBoundsStale)
        {
            // Cleared first, so a request made while the taskbar is being read is not lost
            _taskbarBoundsStale = false;
            var bounds = WindowZOrder.GetTaskbarBounds();
            if (!Nullable.Equals(bounds, _taskbarBounds)) _taskbarAlignmentStale = true;
            _taskbarBounds = bounds;
            lookUpParts = true;
        }
        var bar = _taskbarBounds is { Edge: WindowZOrder.TaskbarEdge.Bottom } b ? b : ((int, int, int, int, WindowZOrder.TaskbarEdge)?)null;
        var screen = bar == null ? DisplayArea.Primary.OuterBounds : default;

        // The Start button, the tray and TaskbarAl only matter on a bottom taskbar when the position is not "left"
        var position = _position;
        var watchParts = bar != null && position != TaskbarDisplayPositions.Left;
        ScreenRect? start = null;
        ScreenRect? tray = null;
        if (watchParts)
        {
            (start, tray) = _taskbarParts.Read(lookUpParts);
            if (_taskbarAlignmentStale)
            {
                _taskbarAlignmentStale = false;
                _taskbarAlignment = WindowZOrder.ReadTaskbarAlignment();
            }
        }
        _watchTaskbarParts = watchParts;

        ScreenRect? lastStart;
        ScreenRect? lastTray;
        lock (_stateLock)
        {
            lastStart = _lastStartRect;
            lastTray = _lastTrayRect;
        }

        var contentChanged = _lastRepositionSignature != _lastSignature;
        var environmentChanged = scale != _lastScale ||
            !Equals(bar, _lastTaskbarBounds) ||
            (bar == null && (screen.X != _lastScreenBounds.X || screen.Y != _lastScreenBounds.Y || screen.Width != _lastScreenBounds.Width || screen.Height != _lastScreenBounds.Height)) ||
            !string.Equals(position, _lastPosition, StringComparison.Ordinal) ||
            start != lastStart || tray != lastTray ||
            _taskbarAlignment != _lastTaskbarAlignment;

        if (!contentChanged && !environmentChanged && _hasTarget)
        {
            // A plain Win32 query: this runs on every tick
            if (WindowZOrder.TryGetWindowRect(_hwnd, out var current) &&
                current.Left == _lastTarget.X && current.Top == _lastTarget.Y &&
                current.Right - current.Left == _lastTarget.Width && current.Bottom - current.Top == _lastTarget.Height)
            {
                return;
            }
            AppWindow.MoveAndResize(_lastTarget);
            return;
        }

        _lastTaskbarBounds = bar;
        _lastScreenBounds = screen;
        _lastRepositionSignature = _lastSignature;
        _lastPosition = position;
        _lastTaskbarAlignment = _taskbarAlignment;
        lock (_stateLock)
        {
            _lastScale = scale;
            _lastStartRect = start;
            _lastTrayRect = tray;
        }

        // Never narrower than the content, so the right edge can't be clipped (e.g. after a display scale change).
        // The width with the same padding on both sides (no overhang) is the strip at the right end; the left end
        // adds its overhang to it. The measured size includes the current padding, which is swapped for that one.
        RootGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var currentPadding = RootGrid.Padding;
        var baseDip = Math.Max(
            Items.Sum(item => item.LogoColumn.Value + item.SessionLabelColumn.Value + item.NumberColumn.Value + ItemFixedDip) + Math.Max(0, Items.Count - 1) * ItemSpacingDip + HorizontalPaddingDip,
            RootGrid.DesiredSize.Width - currentPadding.Left - currentPadding.Right + HorizontalPaddingDip);
        var rightEndWidth = (int)Math.Ceiling((baseDip + ClipSlackDip) * scale);

        var side = TaskbarStripSide.Left;
        var rightEndX = 0;
        if (bar is { } placed)
        {
            var placement = TaskbarPlacement.Decide(
                new ScreenRect(placed.Item1, placed.Item2, placed.Item3, placed.Item4),
                start, tray, _taskbarAlignment, WindowsBuild, rightEndWidth, scale, position);
            side = placement.Side;
            rightEndX = placement.X;
        }

        // Left end: rounded right end, square left end. DWM rounds all four corners or none, so when nothing is
        // to the left of the taskbar we push the window's left end just past the screen edge, where
        // its (rounded) left corners are off-screen, and add the same amount of left padding.
        // Right end: no overhang, the same padding on both sides, small rounded corners at both ends.
        var overhangDip = 0.0;
        if (side == TaskbarStripSide.Left && bar is { } probe)
        {
            var probePoint = new PointInt32(probe.Item1 - 1, probe.Item2 + (probe.Item4 - probe.Item2) / 2);
            if (DisplayArea.GetFromPoint(probePoint, DisplayAreaFallback.None) == null)
            {
                overhangDip = OverhangDip;
            }
        }

        var rounded = side == TaskbarStripSide.Right || overhangDip > 0;
        if (rounded != _roundedCorners)
        {
            _roundedCorners = rounded;
            if (rounded) WindowZOrder.UseSmallRoundedCorners(_hwnd); else WindowZOrder.DisableRoundedCorners(_hwnd);
        }

        RootGrid.Padding = new Thickness(SidePaddingDip + overhangDip, 0, SidePaddingDip, 0);

        var width = side == TaskbarStripSide.Right
            ? rightEndWidth
            : (int)Math.Ceiling((baseDip + overhangDip + ClipSlackDip) * scale);
        var overhang = (int)Math.Ceiling(overhangDip * scale);

        // Flush with the taskbar's bottom edge (and its left edge, or just before the tray), but starting just
        // below the thin line that runs along the taskbar's top edge so the strip never covers it
        var topLine = (int)Math.Ceiling(TopLineDip * scale);
        RectInt32 target;
        if (bar is { } taskbar)
        {
            var x = side == TaskbarStripSide.Right ? rightEndX : taskbar.Item1 - overhang;
            target = new RectInt32(x, taskbar.Item2 + topLine, width,
                Math.Max(1, taskbar.Item4 - taskbar.Item2 - topLine));
        }
        else
        {
            var height = (int)(FallbackHeightDip * scale);
            target = new RectInt32(screen.X, screen.Y + screen.Height - height, width, height);
        }

        lock (_stateLock)
        {
            _lastTarget = target;
            _hasTarget = true;
        }

        var currentPos = AppWindow.Position;
        var currentSize = AppWindow.Size;
        if (currentPos.X != target.X || currentPos.Y != target.Y || currentSize.Width != target.Width || currentSize.Height != target.Height)
        {
            AppWindow.MoveAndResize(target);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed)
        {
            OpenDetailsRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnStripAutomationInvoked(object? sender, EventArgs e)
    {
        try
        {
            if (_closed) return;
            OpenDetailsRequested?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
        }
    }

    private void OnOpenDetailsClick(object sender, RoutedEventArgs e)
    {
        OpenDetailsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenDashboardClick(object sender, RoutedEventArgs e)
    {
        OpenDashboardRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnHideClick(object sender, RoutedEventArgs e)
    {
        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        lock (_timerLock)
        {
            _pollEnabled = false;
            _pollTimer?.Dispose();
            _pollTimer = null;
        }
        _rebuildHold?.Stop();
        _releaseTimer?.Stop();
        _sessionState.Locked -= OnSessionLocked;
        _sessionState.Unlocked -= OnSessionUnlocked;
        _sessionState.Resumed -= OnSessionUnlocked;
        _displayState.Changed -= OnDisplayStateChanged;
        _foregroundWatcher?.Dispose();
        _foregroundWatcher = null;
        _taskbarChangeWatcher?.Dispose();
        _taskbarChangeWatcher = null;
        RootGrid.AutomationInvoked -= OnStripAutomationInvoked;
        _viewModel.Providers.CollectionChanged -= OnProvidersChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _acrylicController?.Dispose();
        _acrylicController = null;
        App.Windows.Remove(this);
    }
}
