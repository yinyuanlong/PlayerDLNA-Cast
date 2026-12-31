using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using PlayerDlna.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace PlayerDlna;

public partial class MainWindow : Window
{
    private const double TopHoverTriggerHeight = 32;
    private const double BottomHoverTriggerHeight = 32;
    private const double HoverExitBuffer = 12;
    private const double FallbackTopPanelHeight = 72;
    private const double FallbackBottomPanelHeight = 56;
    private const int SeekRepeatIntervalMs = 180;
    private const int VolumeRepeatIntervalMs = 120;
    private const int ShortcutOsdDurationMs = 1500;
    private const int IdleAnimationFrameRate = 30;
    private const double IdleRippleStartOpacity = 0.55;
    private const double IdleRippleEndScale = 2.6;
    private static readonly TimeSpan IdleRipplePeriod = TimeSpan.FromSeconds(3.2);
    private static readonly TimeSpan IdleStatusDotPeriod = TimeSpan.FromSeconds(1.6);
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmMouseActivate = 0x0021;
    private const int WmNcLButtonDown = 0x00A1;
    private const int MaNoActivate = 3;
    private const int HtCaption = 2;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly DispatcherTimer _chromeHoverTimer;
    private readonly DispatcherTimer _shortcutOsdTimer;
    private readonly WindowChrome? _windowedChrome;
    private DiagnosticsWindow? _diagnosticsWindow;
    private SettingsWindow? _settingsWindow;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _trayModeEnabled;
    private bool _isHiddenToTray;
    private bool _allowRealClose;
    private Window? _vlcOverlayWindow;
    private bool _vlcOverlayHidden;
    private IntPtr _videoHostBrush;
    // Wired to the file log by App, so the native-side diagnostics below reach the log file.
    internal Action<string>? Log { get; set; }
    private HwndSource? _mainSource;
    private HwndSource? _overlaySource;
    private Storyboard? _idleAnimation;
    private bool _isIdleAnimationRunning;
    private bool _isFullscreen;
    private bool _hasWindowedBounds;
    private bool _isTopPanelHovered;
    private bool _isBottomPanelHovered;
    private DateTime _lastSeekShortcutStepUtc = DateTime.MinValue;
    private DateTime _lastVolumeShortcutStepUtc = DateTime.MinValue;
    private WindowState _savedWindowState = WindowState.Normal;

    public MainWindow()
    {
        InitializeComponent();
        _windowedChrome = WindowChrome.GetWindowChrome(this);
        _chromeHoverTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _chromeHoverTimer.Tick += OnChromeHoverTimerTick;
        _shortcutOsdTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ShortcutOsdDurationMs)
        };
        _shortcutOsdTimer.Tick += OnShortcutOsdTimerTick;
        VideoOverlayLayer.Loaded += OnVideoOverlayLayerLoaded;
        VideoSurface.Loaded += OnVideoSurfaceLoaded;
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        PreviewKeyUp += OnWindowPreviewKeyUp;
        Deactivated += OnWindowDeactivated;
        StateChanged += OnWindowStateChanged;
        LocationChanged += OnWindowBoundsChanged;
        SizeChanged += OnWindowBoundsChanged;
        Closed += OnClosed;

        // Session end (logoff, shutdown) must really close even in tray mode.
        System.Windows.Application.Current.SessionEnding += (_, _) => _allowRealClose = true;

        ApplyWindowChromeState();
        _chromeHoverTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _mainSource = source;
            source.AddHook(OnMainWindowMessage);
        }
    }

    public bool ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            _isTopPanelHovered = false;
            _isBottomPanelHovered = false;

            try
            {
                if (DataContext is MainViewModel vm && vm.MediaPlayer is not null)
                    vm.MediaPlayer.Fullscreen = false;
            }
            catch
            {
            }

            _isFullscreen = false;
            WindowChrome.SetWindowChrome(this, _windowedChrome);
            ResizeMode = ResizeMode.CanResize;

            if (_savedWindowState == WindowState.Maximized)
            {
                // Re-trigger WM_GETMINMAXINFO so the window snaps back to rcWork (showing the taskbar).
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                CenterWindowIfNeeded();
            }

            ApplyWindowChromeState();
            return false;
        }

        _savedWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        _isTopPanelHovered = false;
        _isBottomPanelHovered = false;
        _isFullscreen = true;
        WindowChrome.SetWindowChrome(this, null);
        ResizeMode = ResizeMode.NoResize;

        // If already maximized in windowed mode, cycle Normal -> Maximized to re-query WM_GETMINMAXINFO
        // for the full monitor bounds (covering the taskbar).
        if (WindowState == WindowState.Maximized)
            WindowState = WindowState.Normal;
        WindowState = WindowState.Maximized;

        ApplyWindowChromeState();

        try
        {
            if (DataContext is MainViewModel vm && vm.MediaPlayer is not null)
                vm.MediaPlayer.Fullscreen = true;
        }
        catch
        {
        }

        return true;
    }

    // Brings the window back when a second launch (or later the tray icon) asks for it.
    public void ActivateFromBackground()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();

        // Activate() is refused while another process owns the foreground; a brief topmost toggle
        // is enough to bring the window forward.
        Topmost = true;
        Topmost = false;

        // The tray also hid LibVLCSharp's overlay window; bring that back with this one.
        if (_vlcOverlayHidden)
        {
            _vlcOverlayHidden = false;
            GetVlcOverlayWindow()?.Show();
        }

        // A host control recreated while hidden is back to its light default.
        EnsureVideoHostIsBlack();
    }

    // Tray mode: the close button parks the app in the tray and the window only exists while
    // something plays (or the user summoned it). Switching the mode off restores the window.
    public void SetTrayMode(bool enabled)
    {
        if (_trayModeEnabled == enabled)
            return;

        _trayModeEnabled = enabled;
        if (enabled)
        {
            CreateTrayIcon();
        }
        else
        {
            DisposeTrayIcon();
            if (_isHiddenToTray)
                ShowFromTray();
        }
    }

    private void CreateTrayIcon()
    {
        if (_trayIcon is not null)
            return;

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Text = UiText.TrayTooltip,
            Visible = true
        };
        if (LoadTrayIcon() is { } drawingIcon)
            icon.Icon = drawingIcon;

        icon.DoubleClick += (_, _) => ShowFromTray();
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
                ShowFromTray();
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(UiText.TrayShow, null, (_, _) => ShowFromTray());
        menu.Items.Add(UiText.TrayExit, null, (_, _) => ExitFromTray());
        icon.ContextMenuStrip = menu;

        _trayIcon = icon;
    }

    private static System.Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/AppIcon.ico"))?.Stream;
            if (stream is not null)
            {
                using (stream)
                    return new System.Drawing.Icon(stream);
            }
        }
        catch
        {
        }

        try
        {
            return Environment.ProcessPath is { } path ? System.Drawing.Icon.ExtractAssociatedIcon(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is null)
            return;

        _trayIcon.Visible = false;
        _trayIcon.Icon?.Dispose();
        _trayIcon.Dispose();
        _trayIcon = null;
    }

    private void ShowFromTray()
    {
        _isHiddenToTray = false;
        ActivateFromBackground();
    }

    private void HideToTray()
    {
        _isHiddenToTray = true;
        CloseSubWindows();
        Hide();

        // Hide LibVLCSharp's overlay window as well: it hosts the welcome page and the bars and
        // does not follow its owner's visibility, so alone it would stay as an inert ghost.
        if (GetVlcOverlayWindow() is { IsVisible: true } overlay)
        {
            overlay.Hide();
            _vlcOverlayHidden = true;
        }
    }

    // LibVLCSharp hosts VideoView.Content in an internal top-level window (its airspace fix).
    // There is no public API for it, hence the reflection; the member name is stable in the
    // pinned 3.9.7.1 package.
    private Window? GetVlcOverlayWindow()
    {
        if (_vlcOverlayWindow is { } known)
            return known;

        try
        {
            var property = VideoSurface.GetType().GetProperty("ForegroundWindow",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);
            _vlcOverlayWindow = property?.GetValue(VideoSurface) as Window;
        }
        catch
        {
            // Without the overlay window only the old symptom remains; nothing else depends on it.
        }

        return _vlcOverlayWindow;
    }

    // Parks the owned windows with the main one; they would otherwise float over other apps.
    private void CloseSubWindows()
    {
        var diagnostics = _diagnosticsWindow;
        _diagnosticsWindow = null;
        diagnostics?.Close();

        var settings = _settingsWindow;
        _settingsWindow = null;
        settings?.Close();

        (DataContext as MainViewModel)?.CloseAudioSaveWindow();
    }

    private void ExitFromTray()
    {
        _allowRealClose = true;
        DisposeTrayIcon();
        System.Windows.Application.Current.Shutdown();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            oldVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (e.NewValue is MainViewModel vm)
        {
            vm.PropertyChanged += OnViewModelPropertyChanged;
            VideoOverlayLayer.DataContext = vm;
            ApplyEmptyScreenState(vm.IsEmptyScreen);
        }
        else
        {
            VideoOverlayLayer.DataContext = null;
            ApplyEmptyScreenState(isEmptyScreen: true);
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isFullscreen)
        {
            ToggleFullscreen();
            if (DataContext is MainViewModel vm)
                vm.IsFullscreen = false;
            ShowShortcutOsd("\uE73F", UiText.OsdExitFullscreen);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F11 && !e.IsRepeat)
        {
            var fullscreen = ToggleFullscreen();
            if (DataContext is MainViewModel vm)
                vm.IsFullscreen = fullscreen;
            ShowShortcutOsd(
                fullscreen ? "\uE740" : "\uE73F",
                fullscreen ? UiText.OsdEnterFullscreen : UiText.OsdExitFullscreen);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (DataContext is not MainViewModel viewModel)
            return;

        if (e.Key == Key.Space)
        {
            if (!e.IsRepeat)
            {
                var feedback = viewModel.TogglePlayPauseByShortcut();
                ShowShortcutOsd(feedback.IconGlyph, feedback.Message);
            }

            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Right)
        {
            var now = DateTime.UtcNow;
            if (!e.IsRepeat || (now - _lastSeekShortcutStepUtc).TotalMilliseconds >= SeekRepeatIntervalMs)
            {
                _lastSeekShortcutStepUtc = now;
                var feedback = viewModel.StepSeekByShortcut(e.Key == Key.Right ? 1 : -1);
                ShowShortcutOsd(feedback.IconGlyph, feedback.Message);
            }

            e.Handled = true;
            return;
        }

        if (e.Key is Key.Up or Key.Down)
        {
            var now = DateTime.UtcNow;
            if (!e.IsRepeat || (now - _lastVolumeShortcutStepUtc).TotalMilliseconds >= VolumeRepeatIntervalMs)
            {
                _lastVolumeShortcutStepUtc = now;
                var feedback = viewModel.StepVolumeByShortcut(e.Key == Key.Up ? 5 : -5);
                ShowShortcutOsd(feedback.IconGlyph, feedback.Message);
            }

            e.Handled = true;
        }
    }

    private void OnWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right && DataContext is MainViewModel vm)
            vm.EndShortcutSeek();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.EndShortcutSeek();
    }

    private void ShowShortcutOsd(string iconGlyph, string message)
    {
        ShortcutOsdIcon.Text = iconGlyph;
        ShortcutOsdText.Text = message;
        ShortcutOsdPanel.Visibility = Visibility.Visible;
        _shortcutOsdTimer.Stop();
        _shortcutOsdTimer.Start();
    }

    private void OnShortcutOsdTimerTick(object? sender, EventArgs e)
    {
        _shortcutOsdTimer.Stop();
        ShortcutOsdPanel.Visibility = Visibility.Collapsed;
    }

    // VLC paints into a bare Win32 "static" child window that LibVLCSharp creates below the WPF
    // overlay (an HwndHost: WPF can never draw on top of it, the airspace rule - so the VideoView's
    // own Background never shows). Between two casts, from Opening until the first frame, VLC
    // paints nothing there. The system "static" class has no background brush, so nothing erases
    // the area either and the window shows its default light colour: the white gap.
    // Giving the class a black brush makes Windows erase that gap in black instead.
    // ("static" is shared per process; this app creates no other window of that class.)
    private void OnVideoSurfaceLoaded(object sender, RoutedEventArgs e) => EnsureVideoHostIsBlack();

    // The child window is recreated when the window comes back from the tray, so this runs again
    // on every restore instead of only once at startup.
    private void EnsureVideoHostIsBlack()
    {
        if (TryBlackOutVideoHost())
            return;

        // The host comes with LibVLCSharp's template; retry once the layout settles.
        VideoSurface.LayoutUpdated -= OnVideoSurfaceLayoutUpdated;
        VideoSurface.LayoutUpdated += OnVideoSurfaceLayoutUpdated;
    }

    private void OnVideoSurfaceLayoutUpdated(object? sender, EventArgs e)
    {
        VideoSurface.LayoutUpdated -= OnVideoSurfaceLayoutUpdated;
        if (!TryBlackOutVideoHost())
            VideoSurface.LayoutUpdated += OnVideoSurfaceLayoutUpdated;
    }

    private bool TryBlackOutVideoHost()
    {
        // The internal VideoHwndHost derives from the public HwndHost, so the child HWND is
        // reachable without reflection on the internal type.
        if (FindDescendant<System.Windows.Interop.HwndHost>(VideoSurface) is not { } host)
        {
            Log?.Invoke("video host blackout: no HwndHost in the visual tree yet");
            return false;
        }

        if (host.Handle == IntPtr.Zero)
        {
            Log?.Invoke("video host blackout: HwndHost found but its HWND does not exist yet");
            return false;
        }

        if (_videoHostBrush == IntPtr.Zero)
        {
            _videoHostBrush = CreateSolidBrush(0x000000); // COLORREF is 0x00BBGGRR
            if (_videoHostBrush == IntPtr.Zero)
            {
                Log?.Invoke("video host blackout: CreateSolidBrush failed");
                return false;
            }
        }

        var previous = SetClassLongPtr(host.Handle, GclpHBkground, _videoHostBrush);
        InvalidateRect(host.Handle, IntPtr.Zero, erase: true);
        Log?.Invoke($"video host blackout: hwnd=0x{host.Handle.ToInt64():X} brush applied (previous class brush: 0x{previous.ToInt64():X})");
        return true;
    }

    // The product page ships next to the exe as website\index.html (linked in the project file).
    private void OnOfficialSiteClick(object sender, RoutedEventArgs e)
    {
        // System.IO is spelled out: "Path" alone resolves to the WPF shape.
        var page = System.IO.Path.Combine(AppContext.BaseDirectory, "website", "index.html");
        if (!System.IO.File.Exists(page))
        {
            ShowShortcutOsd("\uE783", UiText.OfficialSiteMissing);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowShortcutOsd("\uE783", UiText.OfficialSiteOpenFailed(ex.Message));
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm)
            return;

        if (e.PropertyName == nameof(MainViewModel.IsEmptyScreen))
            ApplyEmptyScreenState(vm.IsEmptyScreen);
    }

    private void ApplyEmptyScreenState(bool isEmptyScreen)
    {
        EmptyScreenBackdrop.Visibility = isEmptyScreen ? Visibility.Visible : Visibility.Collapsed;
        ApplyChromeVisibility();

        // Tray mode: a cast summons the window, its end sends the window back to the tray.
        if (_trayModeEnabled)
        {
            if (isEmptyScreen)
                HideToTray();
            else
                ShowFromTray();
        }

        var shouldAnimate = isEmptyScreen && SystemParameters.ClientAreaAnimation;
        if (shouldAnimate == _isIdleAnimationRunning)
            return;

        _idleAnimation ??= CreateIdleAnimation();
        if (shouldAnimate)
            _idleAnimation.Begin(EmptyScreenBackdrop, isControllable: true);
        else
            _idleAnimation.Stop(EmptyScreenBackdrop);

        _isIdleAnimationRunning = shouldAnimate;
    }

    // The overlay's content is hosted in a separate LibVLCSharp window. When that window is
    // recreated (tray restore, fullscreen toggles) the animated elements are detached while the
    // storyboard keeps running against nothing, and the flag above then blocks a fresh Begin.
    // Starting over whenever the overlay is back in a visual tree fixes that.
    private void EnsureIdleAnimationAttached()
    {
        if (!_isIdleAnimationRunning || _idleAnimation is null)
            return;

        _idleAnimation.Stop(EmptyScreenBackdrop);
        _idleAnimation.Begin(EmptyScreenBackdrop, isControllable: true);
    }

    private Storyboard CreateIdleAnimation()
    {
        var storyboard = new Storyboard();
        Timeline.SetDesiredFrameRate(storyboard, IdleAnimationFrameRate);

        AddIdleRipple(storyboard, IdleRippleOuter, TimeSpan.Zero);
        AddIdleRipple(storyboard, IdleRippleInner, IdleRipplePeriod / 2);

        var dotPulse = new DoubleAnimation(1, 0.35, IdleStatusDotPeriod)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTargetProperty(dotPulse, new PropertyPath(UIElement.OpacityProperty));
        Storyboard.SetTarget(dotPulse, IdleStatusDot);
        storyboard.Children.Add(dotPulse);

        return storyboard;
    }

    // Targets are set by reference because the overlay lives in a separate window with its own
    // name scope, so resolving x:Name from a storyboard would fail.
    private static void AddIdleRipple(Storyboard storyboard, Ellipse ripple, TimeSpan beginTime)
    {
        var scaleX = new DoubleAnimation(1, IdleRippleEndScale, IdleRipplePeriod) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var scaleY = new DoubleAnimation(1, IdleRippleEndScale, IdleRipplePeriod) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimation(IdleRippleStartOpacity, 0, IdleRipplePeriod);
        Storyboard.SetTargetProperty(scaleX, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleX)"));
        Storyboard.SetTargetProperty(scaleY, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleY)"));
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));

        foreach (var animation in new AnimationTimeline[] { scaleX, scaleY, fade })
        {
            animation.BeginTime = beginTime;
            animation.RepeatBehavior = RepeatBehavior.Forever;
            Storyboard.SetTarget(animation, ripple);
            storyboard.Children.Add(animation);
        }
    }

    private void OnVideoOverlayLayerLoaded(object sender, RoutedEventArgs e)
    {
        // LibVLCSharp.WPF hosts the overlay in its own top-level window. Clicking it must not
        // activate that window, otherwise the shortcuts handled here (Space, F11, Esc, arrows) go dead.
        if (PresentationSource.FromVisual(VideoOverlayLayer) is HwndSource { RootVisual: Window overlayWindow } source &&
            !ReferenceEquals(overlayWindow, this) &&
            !ReferenceEquals(source, _overlaySource))
        {
            _overlaySource?.RemoveHook(OnOverlayWindowMessage);
            _overlaySource = source;
            source.AddHook(OnOverlayWindowMessage);
        }

        EnsureIdleAnimationAttached();
    }

    private IntPtr OnOverlayWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmMouseActivate)
            return IntPtr.Zero;

        handled = true;
        if (!IsActive)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Activate());

        return (IntPtr)MaNoActivate;
    }

    private IntPtr OnMainWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            ApplyMonitorMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void ApplyMonitorMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            return;

        var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref monitorInfo))
            return;

        var bounds = _isFullscreen ? monitorInfo.rcMonitor : monitorInfo.rcWork;
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.ptMaxPosition.x = bounds.left - monitorInfo.rcMonitor.left;
        mmi.ptMaxPosition.y = bounds.top - monitorInfo.rcMonitor.top;
        mmi.ptMaxSize.x = bounds.right - bounds.left;
        mmi.ptMaxSize.y = bounds.bottom - bounds.top;
        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
    }

    private void CenterWindowIfNeeded()
    {
        if (_hasWindowedBounds)
            return;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
        _hasWindowedBounds = true;
    }

    private void OnWindowBoundsChanged(object? sender, EventArgs e)
    {
        if (!_isFullscreen && WindowState == WindowState.Normal && IsVisible)
            _hasWindowedBounds = true;
    }

    private void OnHeaderPanelMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveChromeElement(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2)
        {
            OnMaximizeRestoreWindowClick(sender, e);
            e.Handled = true;
            return;
        }

        if (_isFullscreen)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        ReleaseCapture();
        SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        e.Handled = true;
    }

    private static bool IsInteractiveChromeElement(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or Hyperlink or Slider or Thumb)
                return true;

            current = current switch
            {
                Visual or Visual3D => VisualTreeHelper.GetParent(current),
                ContentElement ce => ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce),
                _ => LogicalTreeHelper.GetParent(current)
            };
        }

        return false;
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreWindowClick(object sender, RoutedEventArgs e)
    {
        if (_isFullscreen)
        {
            var fullscreen = ToggleFullscreen();
            if (DataContext is MainViewModel vm)
                vm.IsFullscreen = fullscreen;
            return;
        }

        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var viewModel = (DataContext as MainViewModel)?.Settings;
        if (viewModel is null)
            return;

        if (_settingsWindow is { IsVisible: true })
        {
            viewModel.Refresh();
            _settingsWindow.Activate();
            return;
        }

        viewModel.Refresh();
        _settingsWindow = new SettingsWindow
        {
            Owner = this,
            DataContext = viewModel
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        var viewModel = (DataContext as MainViewModel)?.Diagnostics;
        if (viewModel is null)
            return;

        if (_diagnosticsWindow is { IsVisible: true })
        {
            viewModel.Refresh();
            _diagnosticsWindow.Activate();
            return;
        }

        viewModel.Refresh();
        _diagnosticsWindow = new DiagnosticsWindow
        {
            Owner = this,
            DataContext = viewModel
        };
        _diagnosticsWindow.Closed += (_, _) => _diagnosticsWindow = null;
        _diagnosticsWindow.Show();
    }

    // Same behaviour as the Up/Down keys: one wheel notch steps the volume by 5 and shows the
    // toast. Nothing in the main window scrolls, so the wheel is free for this.
    private void OnWindowMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var feedback = vm.StepVolumeByShortcut(e.Delta > 0 ? 5 : -5);
            ShowShortcutOsd(feedback.IconGlyph, feedback.Message);
        }

        e.Handled = true;
    }

    private void OnTogglePlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var feedback = vm.TogglePlayPauseByShortcut();
            ShowShortcutOsd(feedback.IconGlyph, feedback.Message);
        }
    }

    private void OnVolumeSliderCommit(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.CommitVolumeChange();
    }

    private void OnVolumeSliderKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            OnVolumeSliderCommit(sender, e);
    }

    private void OnPlaybackSliderDragStarted(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.BeginPlaybackSeek();
    }

    private void OnPlaybackSliderCommit(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.CommitPlaybackSeek();
    }

    private void OnPlaybackSliderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            if (DataContext is MainViewModel vm)
                vm.BeginPlaybackSeek();
        }
    }

    private void OnPlaybackSliderKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            OnPlaybackSliderCommit(sender, e);
    }

    private void ApplyWindowChromeState()
    {
        var hasOuterFrame = !_isFullscreen && WindowState == WindowState.Normal;
        WindowOuterBorder.BorderThickness = hasOuterFrame ? new Thickness(1) : new Thickness(0);

        if (_windowedChrome is not null)
            _windowedChrome.ResizeBorderThickness = hasOuterFrame ? new Thickness(6) : new Thickness(0);

        if (_isFullscreen || WindowState == WindowState.Maximized)
        {
            MaximizeRestoreWindowButton.Content = "\uE923";
            MaximizeRestoreWindowButton.ToolTip = UiText.RestoreWindow;
        }
        else
        {
            MaximizeRestoreWindowButton.Content = "\uE922";
            MaximizeRestoreWindowButton.ToolTip = UiText.MaximizeWindow;
        }

        FullscreenToggleButton.Content = _isFullscreen ? "\uE73F" : "\uE740";
        ApplyChromeVisibility();
    }

    // In a window without video the bars are part of the page and stay put. With video, or in
    // fullscreen, each bar hides until the mouse approaches the edge it belongs to.
    private void ApplyChromeVisibility()
    {
        var keepVisible = !_isFullscreen && DataContext is MainViewModel { IsEmptyScreen: true };
        HeaderPanel.Visibility = keepVisible || _isTopPanelHovered ? Visibility.Visible : Visibility.Collapsed;
        ControlsPanel.Visibility = keepVisible || _isBottomPanelHovered ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnChromeHoverTimerTick(object? sender, EventArgs e)
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
            return;

        if (PresentationSource.FromVisual(this) is null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var screenPos = System.Windows.Forms.Control.MousePosition;
        var localPos = PointFromScreen(new System.Windows.Point(screenPos.X, screenPos.Y));
        var isInsideWindow = localPos.X >= 0 && localPos.X <= ActualWidth &&
                             localPos.Y >= 0 && localPos.Y <= ActualHeight;

        var topHideLimit = Math.Max(
            TopHoverTriggerHeight,
            (HeaderPanel.ActualHeight > 0 ? HeaderPanel.ActualHeight : FallbackTopPanelHeight) + HoverExitBuffer);
        var bottomHideLimit = Math.Max(
            BottomHoverTriggerHeight,
            (ControlsPanel.ActualHeight > 0 ? ControlsPanel.ActualHeight : FallbackBottomPanelHeight) + HoverExitBuffer);

        var isHeaderCaptured = Mouse.Captured is DependencyObject headerCaptured &&
                               IsDescendantOf(headerCaptured, HeaderPanel);
        var nextTopHovered = isHeaderCaptured || (isInsideWindow &&
            (_isTopPanelHovered ? localPos.Y <= topHideLimit : localPos.Y <= TopHoverTriggerHeight));

        var isSliderCaptured = Mouse.Captured is DependencyObject captured &&
                               IsDescendantOf(captured, ControlsPanel);
        var nextBottomHovered = isSliderCaptured || (isInsideWindow &&
            (_isBottomPanelHovered
                ? localPos.Y >= ActualHeight - bottomHideLimit
                : localPos.Y >= ActualHeight - BottomHoverTriggerHeight));

        if (nextTopHovered != _isTopPanelHovered || nextBottomHovered != _isBottomPanelHovered)
        {
            _isTopPanelHovered = nextTopHovered;
            _isBottomPanelHovered = nextBottomHovered;
            ApplyChromeVisibility();
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && (_isTopPanelHovered || _isBottomPanelHovered))
        {
            _isTopPanelHovered = false;
            _isBottomPanelHovered = false;
        }

        if (!_isFullscreen && WindowState == WindowState.Normal && IsVisible)
            _hasWindowedBounds = true;

        ApplyWindowChromeState();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : class
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            var descendant = FindDescendant<T>(child);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    // In tray mode the close button parks the app in the tray instead of quitting; real exits go
    // through the tray menu, application shutdown or the end of the Windows session.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_trayModeEnabled && !_allowRealClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        base.OnClosing(e);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _chromeHoverTimer.Stop();
        _shortcutOsdTimer.Stop();
        _mainSource?.RemoveHook(OnMainWindowMessage);
        _overlaySource?.RemoveHook(OnOverlayWindowMessage);
        if (_isIdleAnimationRunning)
            _idleAnimation?.Stop(EmptyScreenBackdrop);
        DisposeTrayIcon();

        if (_videoHostBrush != IntPtr.Zero)
        {
            DeleteObject(_videoHostBrush);
            _videoHostBrush = IntPtr.Zero;
        }

        var diagnostics = _diagnosticsWindow;
        _diagnosticsWindow = null;
        diagnostics?.Close();

        var settings = _settingsWindow;
        _settingsWindow = null;
        settings?.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // GCLP_HBRBACKGROUND: replaces the brush Windows uses to erase a window before it is painted.
    private const int GclpHBkground = -10;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(int color);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr rect, bool erase);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
