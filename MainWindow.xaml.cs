using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AgentsWinBar.ViewModels;
using AgentsWinBar.Views;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Win32;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace AgentsWinBar;

/// <summary>
/// Native API for window customization and mouse hooks.
/// </summary>
internal static class NativeMethods
{
    // DWM constants
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    // Mouse hook constants
    public const int WH_MOUSE_LL = 14;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_MBUTTONDOWN = 0x0207;

    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// Apply rounded corners to the window.
    /// </summary>
    public static void ApplyRoundedCorners(IntPtr hwnd)
    {
        int cornerPreference = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, Marshal.SizeOf<int>());
    }
}

/// <summary>
/// Main flyout window for displaying usage data.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ISettingsService _settingsService;
    private readonly UISettings _uiSettings;
    private TaskbarIcon? _trayIcon;
    private const int BaseWindowWidth = 400;
    private int WindowWidth => WindowPixels.For(BaseWindowWidth, CurrentScale());
    /// <summary>The flyout's original fixed height, now its minimum: it grows to fit every provider card (FitFlyoutHeight).</summary>
    private const int WindowHeight = 480;
    private const int WindowMarginRight = 7;  // Adjusted for window shadow (target: 15px from edge)
    private const int WindowMarginBottom = 2; // Adjusted for window shadow (target: 10px from taskbar)
    /// <summary>Space kept between a work-area-tall flyout and the top of the screen (DIPs).</summary>
    private const double WindowTopGapDip = 12;
    /// <summary>The last fitted height (physical pixels), so a reopened flyout starts at its right size.</summary>
    private int _windowHeight = WindowHeight;
    /// <summary>
    /// The work area the flyout was opened on. Kept from ShowWindow because, mid-slide, the window still overlaps the
    /// right edge, where a fresh lookup could return a neighbouring monitor.
    /// </summary>
    private RectInt32 _flyoutWorkArea;
    private MainPage? _cardsPage;
    private bool _isWindowVisible;
    private IDisposable? _costDemand;
    private bool _isAnimating;
    private bool _isShowingAnimation;  // Track animation direction
    private DispatcherTimer? _animationTimer;
    private int _animationStep;
    private int _startX;
    private int _targetX;
    private int _fixedY;
    private IntPtr _mouseHookId = IntPtr.Zero;
    private NativeMethods.LowLevelMouseProc? _mouseProc;
    private GCHandle _mouseProcHandle;
    private DesktopAcrylicController? _acrylicController;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private WindowZOrder.ForegroundWatcher? _flyoutForegroundWatcher;
    private OverlayWindow? _overlay;
    private TaskbarWindow? _taskbarWindow;
    private ToggleMenuFlyoutItem? _overlayMenuItem;

    // Animation settings (from configuration)
    private int ShowAnimationDurationMs => _settingsService.Settings.Animation.ShowDurationMs;
    private int HideAnimationDurationMs => _settingsService.Settings.Animation.HideDurationMs;
    private int AnimationSteps => _settingsService.Settings.Animation.Steps;

    public MainWindow()
    {
        InitializeComponent();

        // Get services from DI
        _viewModel = App.Services.GetRequiredService<MainViewModel>();
        _viewModel.ExitRequested += OnExitRequested;
        _settingsService = App.Services.GetRequiredService<ISettingsService>();

        // Initialize UISettings for theme detection
        _uiSettings = new UISettings();
        _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;

        // Configure window for flyout style (borderless)
        ConfigureWindow();

        // Set up Acrylic backdrop (like OS system tray) after ConfigureWindow so a configure failure leaves no active controller
        SetupAcrylicBackdrop();

        // Handle window keyboard events
        ContentFrame.KeyDown += OnKeyDown;

        // Cleanup on close
        Closed += OnWindowClosed;

        // Navigate to main page
        ContentFrame.Navigated += OnFrameNavigated;
        ContentFrame.Navigate(typeof(MainPage));

        // Create tray icon after window is loaded
        ContentFrame.Loaded += OnContentLoaded;
    }

    #region Light Dismiss Mouse Hook

    private void InstallMouseHook()
    {
        if (_mouseHookId != IntPtr.Zero) return;

        _mouseProc = MouseHookCallback;
        // Pin the delegate to prevent GC from collecting it while the hook is active
        _mouseProcHandle = GCHandle.Alloc(_mouseProc);

        using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = NativeMethods.GetModuleHandle(curModule?.ModuleName ?? string.Empty);
        _mouseHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
    }

    private void UninstallMouseHook()
    {
        if (_mouseHookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHookId);
            _mouseHookId = IntPtr.Zero;
        }

        // Free the pinned delegate
        if (_mouseProcHandle.IsAllocated)
        {
            _mouseProcHandle.Free();
        }
        _mouseProc = null;
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isWindowVisible && !_isAnimating)
        {
            var msg = (int)wParam;
            if (msg == NativeMethods.WM_LBUTTONDOWN ||
                msg == NativeMethods.WM_RBUTTONDOWN ||
                msg == NativeMethods.WM_MBUTTONDOWN)
            {
                var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                var clickPoint = new System.Drawing.Point(hookStruct.pt.x, hookStruct.pt.y);

                // Get window bounds
                var windowPos = AppWindow.Position;
                var windowSize = AppWindow.Size;
                var windowRect = new System.Drawing.Rectangle(
                    windowPos.X, windowPos.Y,
                    windowSize.Width, windowSize.Height);

                // If click is outside the window, hide it
                if (!windowRect.Contains(clickPoint))
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isWindowVisible && !_isAnimating)
                        {
                            HideWindow();
                        }
                    });
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    #endregion

    private void OnFrameNavigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        // Follow only the page on show: a released or replaced page must not resize the flyout or stay referenced
        if (_cardsPage != null && !ReferenceEquals(_cardsPage, e.Content))
        {
            _cardsPage.CardsHeightChanged -= OnCardsHeightChanged;
            _cardsPage = null;
        }
        if (e.Content is MainPage mainPage)
        {
            if (!ReferenceEquals(_cardsPage, mainPage))
            {
                _cardsPage = mainPage;
                mainPage.CardsHeightChanged += OnCardsHeightChanged;
            }
            mainPage.SettingsRequested -= OnSettingsRequested;
            mainPage.SettingsRequested += OnSettingsRequested;
            mainPage.DashboardRequested -= OnDashboardRequested;
            mainPage.DashboardRequested += OnDashboardRequested;
            mainPage.ProviderDetailRequested -= OnProviderDetailRequested;
            mainPage.ProviderDetailRequested += OnProviderDetailRequested;
            mainPage.SetFlyoutVisible(_isWindowVisible);
        }
        else if (e.Content is ProviderDetailPage detailPage)
        {
            detailPage.BackRequested -= OnBackRequested;
            detailPage.BackRequested += OnBackRequested;
        }
    }

    private void OnSettingsRequested(object? sender, EventArgs e)
    {
        try
        {
            var settingsWindow = App.Windows.OfType<SettingsWindow>().FirstOrDefault() ?? new SettingsWindow();
            settingsWindow.Activate();
        }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Opening Settings failed"); }
    }

    private void OnDashboardRequested(object? sender, EventArgs e)
    {
        try
        {
            // The dashboard window is kept (hidden) after its first close, so this reuses it
            var dashboard = App.Windows.OfType<DashboardAppWindow>().FirstOrDefault() ?? new DashboardAppWindow();
            dashboard.ShowDashboard();
            // The flyout is a quick glance; once the full dashboard is open it only gets in the way
            HideWindow();
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Opening the dashboard failed");
            App.LogHandled("Opening the dashboard failed", ex);
        }
    }

    private void OnProviderDetailRequested(object? sender, UsageData data)
    {
        ContentFrame.Navigate(typeof(ProviderDetailPage), data,
            new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
    }

    private void OnBackRequested(object? sender, EventArgs e)
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        }
    }

    private void OnContentLoaded(object sender, RoutedEventArgs e)
    {
        ContentFrame.Loaded -= OnContentLoaded;

        // Create and configure tray icon
        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "AgentsWinBar - AI Usage Monitor",
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(ToggleWindow),
            // The library's secondary WinUI window can show its flyout before XamlRoot exists.
            ContextMenuMode = ContextMenuMode.PopupMenu
        };

        // Native popup mode invokes commands rather than WinUI Click events.
        var contextMenu = new MenuFlyout();

        _overlayMenuItem = new ToggleMenuFlyoutItem
        {
            Text = "Always-on overlay",
            Icon = new FontIcon { Glyph = "" },
            IsChecked = _settingsService.Settings.AlwaysOnOverlayEnabled,
            Command = new RelayCommand(ToggleOverlay)
        };
        contextMenu.Items.Add(_overlayMenuItem);

        var settingsItem = new MenuFlyoutItem
        {
            Text = "Settings",
            Icon = new FontIcon { Glyph = "\uE713" },
            Command = new RelayCommand(() => OnSettingsRequested(null, EventArgs.Empty))
        };
        contextMenu.Items.Add(settingsItem);

        contextMenu.Items.Add(new MenuFlyoutSeparator());

        var quitItem = new MenuFlyoutItem
        {
            Text = "Quit",
            Icon = new FontIcon { Glyph = "\uE7E8" },
            Command = new RelayCommand(() => _viewModel.ExitCommand.ExecuteAsync(null).SafeFireAndForget(
                onError: ex => App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Exit failed")))
        };
        contextMenu.Items.Add(quitItem);

        _trayIcon.ContextFlyout = contextMenu;

        // Set the icon using System.Drawing generated icon
        UpdateTrayIcon();

        // Initialize tray icon for this window (may fail when running without an Explorer shell, e.g. virtual desktops)
        try
        {
            // Its efficiency mode also drops the process to idle priority (see EfficiencyMode), here and in Hide and Show
            _trayIcon.ForceCreate(enablesEfficiencyMode: false);
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<MainWindow>>().LogWarning(ex, "Tray icon could not be created");
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        // App activated the window (off-screen) at launch. HideWindow() only hides a flyout that is open, so a minimized
        // start hides it here: otherwise the window stays shown off-screen, rendering and holding its surfaces, until
        // the flyout is first opened and closed.
        if (_settingsService.Settings.StartMinimized) WindowExtensions.Hide(this, enableEfficiencyMode: false);
        else ShowWindow();

        // Always-on overlay (restores the saved on/off state, and follows later settings changes)
        _settingsService.SettingsChanged += OnSettingsChanged;
        ApplyOverlaySetting();
        ApplyTaskbarSetting();

        // Efficiency mode waits until the strip and overlay are on screen, so they do not appear later than they need to
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_isWindowVisible) EfficiencyMode.Set(true);
        });
    }

    #region Always-on Overlay

    private void ToggleOverlay()
    {
        try
        {
            _settingsService.Settings.AlwaysOnOverlayEnabled = !_settingsService.Settings.AlwaysOnOverlayEnabled;
            if (_overlayMenuItem != null) _overlayMenuItem.IsChecked = _settingsService.Settings.AlwaysOnOverlayEnabled;
            // Quiet save: toggling the overlay must not trigger a usage refetch.
            _settingsService.SaveQuietAsync().SafeFireAndForget(
                onError: ex => App.Services.GetRequiredService<ILogger<MainWindow>>().LogWarning(ex, "Overlay setting save failed"));
            ApplyOverlaySetting();
        }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Overlay toggle failed"); }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyOverlaySetting();
            ApplyTaskbarSetting();
        });
    }

    /// <summary>
    /// Creates or closes the taskbar strip so it matches the saved setting, and moves a shown strip to the saved
    /// position (a new strip reads the position itself). With every provider set to None for the strip there is nothing
    /// to show, so the strip stays closed (the setting itself is kept) instead of leaving an empty box on the taskbar.
    /// </summary>
    private void ApplyTaskbarSetting()
    {
        var settings = _settingsService.Settings;
        var enabled = settings.TaskbarDisplayEnabled && MiniDisplaySelection.HasContent(settings, MiniDisplay.Strip);

        if (enabled && _taskbarWindow != null)
        {
            _taskbarWindow.ApplyPositionSetting(_settingsService.Settings.TaskbarDisplayPosition);
        }
        else if (enabled && _taskbarWindow == null)
        {
            _taskbarWindow = new TaskbarWindow();
            _taskbarWindow.OpenDetailsRequested += (_, _) => ToggleWindow();
            _taskbarWindow.OpenDashboardRequested += OnDashboardRequested;
            _taskbarWindow.HideRequested += (_, _) =>
            {
                _settingsService.Settings.TaskbarDisplayEnabled = false;
                _settingsService.SaveQuietAsync().SafeFireAndForget(onError: _ => { });
                ApplyTaskbarSetting();
            };
            _taskbarWindow.Closed += (_, _) => _taskbarWindow = null;
            _taskbarWindow.ShowStrip();
        }
        else if (!enabled && _taskbarWindow != null)
        {
            var strip = _taskbarWindow;
            _taskbarWindow = null;
            strip.Close();
        }
    }

    /// <summary>
    /// Creates or closes the overlay so it matches the saved setting. Like the strip, it stays closed while every provider
    /// is set to None for it; the menu item keeps the setting's tick and says why nothing is on screen.
    /// </summary>
    private void ApplyOverlaySetting()
    {
        var settings = _settingsService.Settings;
        var hasContent = MiniDisplaySelection.HasContent(settings, MiniDisplay.Overlay);

        if (_overlayMenuItem != null)
        {
            _overlayMenuItem.IsChecked = settings.AlwaysOnOverlayEnabled;
            _overlayMenuItem.Text = hasContent ? "Always-on overlay" : "Always-on overlay (nothing picked in Settings)";
        }

        var enabled = settings.AlwaysOnOverlayEnabled && hasContent;

        if (enabled && _overlay == null)
        {
            _overlay = new OverlayWindow();
            _overlay.OpenDetailsRequested += (_, _) => ToggleWindow();
            _overlay.HideRequested += (_, _) =>
            {
                _settingsService.Settings.AlwaysOnOverlayEnabled = false;
                _settingsService.SaveQuietAsync().SafeFireAndForget(onError: _ => { });
                ApplyOverlaySetting();
            };
            _overlay.Closed += (_, _) => _overlay = null;
            _overlay.ShowOverlay();
        }
        else if (!enabled && _overlay != null)
        {
            var overlay = _overlay;
            _overlay = null;
            overlay.Close();
        }
    }

    #endregion

    /// <summary>
    /// Updates the tray icon based on current theme.
    /// </summary>
    private void UpdateTrayIcon()
    {
        if (_trayIcon == null) return;

        var icon = CreateTrayIcon();
        _trayIcon.UpdateIcon(icon);
    }

    /// <summary>
    /// Creates a tray icon based on the taskbar theme.
    /// Uses dark icon for light taskbar, white icon for dark taskbar.
    /// </summary>
    private static Icon CreateTrayIcon()
    {
        var isLightTaskbar = IsTaskbarLightTheme();
        var iconName = isLightTaskbar ? "app-dark.ico" : "app.ico";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", iconName);
        return new Icon(iconPath);
    }

    /// <summary>
    /// Detects if the Windows taskbar is using a light theme.
    /// </summary>
    private static bool IsTaskbarLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("SystemUsesLightTheme");
            return value is int intValue && intValue == 1;
        }
        catch
        {
            return false; // Default to dark theme on error
        }
    }

    /// <summary>
    /// Sets up Acrylic backdrop (like OS system tray flyout).
    /// </summary>
    private void SetupAcrylicBackdrop()
    {
        if (!DesktopAcrylicController.IsSupported()) return;

        _acrylicController = new DesktopAcrylicController();

        // Configure backdrop with theme awareness
        _backdropConfiguration = new SystemBackdropConfiguration
        {
            IsInputActive = true
        };
        UpdateBackdropTheme();

        _acrylicController.SetSystemBackdropConfiguration(_backdropConfiguration);
        _acrylicController.AddSystemBackdropTarget(
            WinRT.CastExtensions.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>(this));

        // Listen for theme changes on the root element
        if (Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged += OnActualThemeChanged;
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateBackdropTheme();
    }

    private void UpdateBackdropTheme()
    {
        if (_backdropConfiguration == null) return;

        // Get the actual theme from the root element or system
        var theme = SystemBackdropTheme.Default;
        if (Content is FrameworkElement rootElement)
        {
            theme = rootElement.ActualTheme switch
            {
                ElementTheme.Light => SystemBackdropTheme.Light,
                ElementTheme.Dark => SystemBackdropTheme.Dark,
                _ => SystemBackdropTheme.Default
            };
        }
        _backdropConfiguration.Theme = theme;
    }

    /// <summary>
    /// Called when the system color values change (theme change).
    /// </summary>
    private void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        // Update icon on UI thread
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateTrayIcon();
        });
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _costDemand?.Dispose();
        _costDemand = null;
        _viewModel.SetFlyoutVisible(false);
        if (Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged -= OnActualThemeChanged;
        }
        StopAnimationTimer();
        UninstallMouseHook();
        StopFlyoutForegroundWatcher();
        if (_cardsPage != null) _cardsPage.CardsHeightChanged -= OnCardsHeightChanged;
        _cardsPage = null;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _overlay?.Close();
        _overlay = null;
        _taskbarWindow?.Close();
        _taskbarWindow = null;
        _acrylicController?.Dispose();
        _trayIcon?.Dispose();
        _viewModel.ExitRequested -= OnExitRequested;
        _viewModel.Dispose();
    }

    private void OnExitRequested(object? sender, EventArgs e)
    {
        try { App.Current.ExitApplication(); }
        catch (Exception ex) { App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Application exit failed"); }
    }

    private void StopFlyoutForegroundWatcher()
    {
        _flyoutForegroundWatcher?.Dispose();
        _flyoutForegroundWatcher = null;
    }

    private void ToggleWindow()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isWindowVisible)
            {
                HideWindow();
            }
            else
            {
                ShowWindow();
            }
        });
    }

    private void ShowWindow()
    {
        if (_isAnimating) return;

        // Calculate positions
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        if (displayArea == null) return;

        var workArea = displayArea.WorkArea;
        _flyoutWorkArea = workArea;
        var finalX = workArea.X + workArea.Width - WindowWidth - WindowMarginRight;
        // Start at the height that fitted the cards last time (within this work area); FitFlyoutHeight corrects it once
        // the fresh page is laid out
        var height = Math.Clamp(_windowHeight, 1, FlyoutHeight.Max(workArea.Height, WindowMarginBottom, WindowTopGapDip, CurrentScale()));
        _fixedY = workArea.Y + workArea.Height - height - WindowMarginBottom;

        // Start from right edge (off-screen)
        _startX = workArea.X + workArea.Width;
        _targetX = finalX;

        // The page is dropped while the flyout is hidden (see ReleaseFlyoutPage): build a fresh one
        if (ContentFrame.Content is not (MainPage or ProviderDetailPage))
        {
            ContentFrame.Navigate(typeof(MainPage), null, new SuppressNavigationTransitionInfo());
            ContentFrame.BackStack.Clear();
        }

        // Flush any card/status updates deferred while the flyout was hidden before showing
        if (ContentFrame.Content is MainPage mainPage)
        {
            mainPage.SetFlyoutVisible(true);
        }

        // Position window at start location (off-screen right)
        AppWindow.MoveAndResize(new RectInt32(_startX, _fixedY, WindowWidth, height));

        WindowExtensions.Show(this, disableEfficiencyMode: false);
        EfficiencyMode.Set(false);
        Activate();
        _isWindowVisible = true;
        // A page that is already laid out (the first open) raises no size change: check its height once now
        DispatcherQueue.TryEnqueue(FitFlyoutHeight);
        _viewModel.SetFlyoutVisible(true);
        _costDemand ??= _viewModel.AcquireCostDemand();
        _viewModel.RefreshIfStaleAsync(TimeSpan.FromMinutes(2)).SafeFireAndForget(
            onError: ex => App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Flyout stale refresh failed"));

        // Win the foreground even when another app (or a topmost window) owns it
        var hwnd = WindowNative.GetWindowHandle(this);
        WindowZOrder.ForceForeground(hwnd);

        // Stay above windows that become topmost while the flyout is open
        _flyoutForegroundWatcher ??= new WindowZOrder.ForegroundWatcher(() =>
        {
            if (_isWindowVisible)
            {
                WindowZOrder.AssertTopmost(hwnd);
            }
        });

        // Install mouse hook for light dismiss
        InstallMouseHook();

        // Animate window sliding left
        PlaySlideAnimation(isShowing: true);
    }

    private void OnCardsHeightChanged(object? sender, EventArgs e)
    {
        // After the layout pass that raised it, not inside it
        if (_isWindowVisible) DispatcherQueue.TryEnqueue(FitFlyoutHeight);
    }

    /// <summary>
    /// Sizes the open flyout to show every provider card without scrolling when the work area has room (it scrolls only
    /// when they cannot all fit), keeping its bottom edge, width and x. The slide animation keeps re-applying
    /// <see cref="_fixedY"/>, so the new top is used from the next step on. The provider detail page keeps the height.
    /// </summary>
    private void FitFlyoutHeight()
    {
        try
        {
            if (!_isWindowVisible || (_isAnimating && !_isShowingAnimation)) return;
            if (ContentFrame.Content is not MainPage page || !page.CardsMeasured) return;
            var workArea = _flyoutWorkArea;
            if (workArea.Height <= 0) return;
            var scale = CurrentScale();
            var chrome = AppWindow.Size.Height - AppWindow.ClientSize.Height;
            var height = FlyoutHeight.Fit(page.FullHeight(), scale, chrome, WindowPixels.For(WindowHeight, scale),
                FlyoutHeight.Max(workArea.Height, WindowMarginBottom, WindowTopGapDip, scale));
            _windowHeight = height;
            if (Math.Abs(height - AppWindow.Size.Height) <= 1) return;
            _fixedY = workArea.Y + workArea.Height - height - WindowMarginBottom;
            AppWindow.MoveAndResize(new RectInt32(AppWindow.Position.X, _fixedY, WindowWidth, height));
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<ILogger<MainWindow>>().LogError(ex, "Fitting the flyout height failed");
        }
    }

    private double CurrentScale()
    {
        var scale = ContentFrame.XamlRoot?.RasterizationScale ?? 0;
        if (scale > 0) return scale;
        var dpi = NativeMethods.GetDpiForWindow(WindowNative.GetWindowHandle(this));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void HideWindow()
    {
        if (_isAnimating) return;
        if (!_isWindowVisible) return;

        // Uninstall mouse hook
        UninstallMouseHook();

        // Get work area to determine target position (off-screen right)
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workAreaRight = displayArea?.WorkArea.X + displayArea?.WorkArea.Width ?? AppWindow.Position.X + WindowWidth;

        // Animate window sliding right (off-screen)
        _startX = AppWindow.Position.X;
        _targetX = workAreaRight;

        PlaySlideAnimation(isShowing: false);
    }

    private void PlaySlideAnimation(bool isShowing)
    {
        _isAnimating = true;
        _isShowingAnimation = isShowing;
        _animationStep = 0;

        // Fluent Design: show=150ms, hide=100ms
        var duration = isShowing ? ShowAnimationDurationMs : HideAnimationDurationMs;
        var interval = duration / AnimationSteps;

        // Stop and clean up existing timer
        StopAnimationTimer();

        _animationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(interval)
        };

        _animationTimer.Tick += OnAnimationTick;
        _animationTimer.Start();
    }

    private void OnAnimationTick(object? sender, object e)
    {
        if (_animationTimer == null) return;

        var isShowing = _isShowingAnimation;

        _animationStep++;
        var progress = (double)_animationStep / AnimationSteps;

        // Fluent Design easing functions
        // Show: Decelerate (Fast Out, Slow In)
        // Hide: Accelerate (Slow Out, Fast In)
        var easedProgress = isShowing
            ? 1 - Math.Pow(1 - progress, 3)  // Decelerate: ease-out
            : Math.Pow(progress, 3);          // Accelerate: ease-in

        var currentX = (int)(_startX + (_targetX - _startX) * easedProgress);
        AppWindow.Move(new PointInt32(currentX, _fixedY));

        if (_animationStep >= AnimationSteps)
        {
            StopAnimationTimer();
            _isAnimating = false;

            if (!isShowing)
            {
                HideFlyoutWindow();
                _isWindowVisible = false;
                if (ContentFrame.Content is MainPage mainPage)
                {
                    mainPage.SetFlyoutVisible(false);
                }
                _costDemand?.Dispose();
                _costDemand = null;
                _viewModel.SetFlyoutVisible(false);
                StopFlyoutForegroundWatcher();
                ReleaseFlyoutPage();
            }
        }
    }

    private void HideFlyoutWindow()
    {
        WindowExtensions.Hide(this, enableEfficiencyMode: false);
        EfficiencyMode.Set(true);
    }

    /// <summary>
    /// Drops the flyout's page once the flyout is hidden; ShowWindow builds a fresh one. A completed click on any button
    /// in the page left the process drawing frames in bursts, 15-30 ms of CPU every second, until it restarted, and only
    /// discarding the page's element tree stopped it (measured 26 Nov 2026; the cause inside WinUI is not known).
    /// Navigating away runs the page's OnNavigatedFrom, so it unhooks from the view model and can be collected.
    /// </summary>
    private void ReleaseFlyoutPage()
    {
        if (ContentFrame.Content is not (MainPage or ProviderDetailPage)) return;
        ContentFrame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo());
        ContentFrame.BackStack.Clear();
    }

    private void StopAnimationTimer()
    {
        if (_animationTimer != null)
        {
            _animationTimer.Stop();
            _animationTimer.Tick -= OnAnimationTick;
            _animationTimer = null;
        }
    }

    private void ConfigureWindow()
    {
        var appWindow = AppWindow;
        var presenter = appWindow.Presenter as OverlappedPresenter;

        if (presenter != null)
        {
            // Configure as borderless popup-style window
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true; // Above other apps (animation stays above taskbar)

            // Remove title bar completely (keep border for shadow)
            presenter.SetBorderAndTitleBar(true, false);
        }

        // Get window handle, hide from taskbar and Alt+Tab, and apply rounded corners
        var hwnd = WindowNative.GetWindowHandle(this);
        WindowZOrder.HideFromSwitchers(appWindow, hwnd);
        NativeMethods.ApplyRoundedCorners(hwnd);

        appWindow.Resize(new SizeInt32(WindowWidth, WindowHeight));
        appWindow.Title = "AgentsWinBar";

        // Position window off-screen initially (right edge for horizontal slide animation)
        var displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        if (displayArea != null)
        {
            var workArea = displayArea.WorkArea;
            var initialX = workArea.X + workArea.Width; // Off-screen right
            var initialY = workArea.Y + workArea.Height - WindowHeight - WindowMarginBottom;
            appWindow.Move(new PointInt32(initialX, initialY));
        }
    }

    public void ShowFlyout()
    {
        ShowWindow();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            if (ContentFrame.CanGoBack)
            {
                ContentFrame.GoBack();
            }
            else
            {
                HideWindow();
            }
        }
    }
}
