using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Navigation;
using System.Windows.Threading;
using PlayerDlna.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace PlayerDlna;

public partial class MainWindow : Window
{
    private const double TopHoverTriggerHeight = 28;
    private const double BottomHoverTriggerHeight = 28;
    private const double HoverExitBuffer = 12;
    private const double FallbackTopPanelHeight = 120;
    private const double FallbackBottomPanelHeight = 72;
    private const int SeekRepeatIntervalMs = 180;
    private const int VolumeRepeatIntervalMs = 120;
    private const int ShortcutOsdDurationMs = 1500;

    private readonly DispatcherTimer _fullscreenHoverTimer;
    private readonly DispatcherTimer _shortcutOsdTimer;
    private DebugWindow? _debugWindow;
    private bool _isFullscreen;
    private bool _isTopPanelHovered;
    private bool _isBottomPanelHovered;
    private DateTime _lastSeekShortcutStepUtc = DateTime.MinValue;
    private DateTime _lastVolumeShortcutStepUtc = DateTime.MinValue;
    private WindowState _savedWindowState;
    private WindowStyle _savedWindowStyle;
    private ResizeMode _savedResizeMode;
    private GridLength _savedVideoRowHeight;

    public MainWindow()
    {
        InitializeComponent();
        _fullscreenHoverTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _fullscreenHoverTimer.Tick += OnFullscreenHoverTimerTick;
        _shortcutOsdTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ShortcutOsdDurationMs)
        };
        _shortcutOsdTimer.Tick += OnShortcutOsdTimerTick;
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        PreviewKeyUp += OnWindowPreviewKeyUp;
        Deactivated += OnWindowDeactivated;
        StateChanged += OnWindowStateChanged;
        Closed += OnClosed;
    }

    public bool ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            _fullscreenHoverTimer.Stop();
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

            WindowStyle = _savedWindowStyle;
            ResizeMode = _savedResizeMode;
            WindowState = _savedWindowState;
            Background = System.Windows.Media.Brushes.Black;
            RootGrid.Margin = new Thickness(16);
            _isFullscreen = false;
            ApplyPlayerChromeLayout();
            return false;
        }

        _savedWindowState = WindowState;
        _savedWindowStyle = WindowStyle;
        _savedResizeMode = ResizeMode;
        _savedVideoRowHeight = VideoRow.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Background = System.Windows.Media.Brushes.Black;
        RootGrid.Margin = new Thickness(0);
        _isTopPanelHovered = false;
        _isBottomPanelHovered = false;
        _isFullscreen = true;
        ApplyPlayerChromeLayout();

        try
        {
            if (DataContext is MainViewModel vm && vm.MediaPlayer is not null)
                vm.MediaPlayer.Fullscreen = true;
        }
        catch
        {
        }

        _fullscreenHoverTimer.Start();
        return true;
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
            EmptyScreenBackdrop.DataContext = vm;
            EmptyScreenBackdrop.Visibility = vm.IsEmptyScreen ? Visibility.Visible : Visibility.Collapsed;
            ApplyDebugWindowState(vm.IsDebugVisible);
        }
        else
        {
            EmptyScreenBackdrop.DataContext = null;
            EmptyScreenBackdrop.Visibility = Visibility.Visible;
            ApplyDebugWindowState(false);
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

    private void OnLinkRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }

        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm)
            return;

        if (e.PropertyName == nameof(MainViewModel.IsDebugVisible))
            ApplyDebugWindowState(vm.IsDebugVisible);
        else if (e.PropertyName == nameof(MainViewModel.IsEmptyScreen))
            EmptyScreenBackdrop.Visibility = vm.IsEmptyScreen ? Visibility.Visible : Visibility.Collapsed;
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

    private void ApplyPlayerChromeLayout()
    {
        if (!_isFullscreen)
        {
            HeaderPanel.Visibility = Visibility.Visible;
            HeaderPanel.Margin = new Thickness(0, 0, 0, 8);
            HeaderPanel.CornerRadius = new CornerRadius(8);
            HeaderPanel.BorderThickness = new Thickness(1);
            WindowControlButtonsPanel.Visibility = Visibility.Collapsed;

            ControlsPanel.Visibility = Visibility.Visible;
            ControlsPanel.CornerRadius = new CornerRadius(8);
            ControlsPanel.BorderThickness = new Thickness(1);

            Grid.SetRow(VideoPanel, 1);
            Grid.SetRowSpan(VideoPanel, 1);
            VideoRow.Height = _savedVideoRowHeight;
            VideoPanel.Margin = new Thickness(0, 0, 0, 8);
            VideoPanel.CornerRadius = new CornerRadius(6);
            return;
        }

        var showTop = _isTopPanelHovered;
        var showBottom = _isBottomPanelHovered;

        HeaderPanel.Visibility = showTop ? Visibility.Visible : Visibility.Collapsed;
        HeaderPanel.Margin = new Thickness(0);
        HeaderPanel.CornerRadius = new CornerRadius(0);
        HeaderPanel.BorderThickness = new Thickness(0, 0, 0, 1);
        WindowControlButtonsPanel.Visibility = Visibility.Visible;
        MaximizeRestoreWindowButton.Content = "\uE923";
        MaximizeRestoreWindowButton.ToolTip = UiText.RestoreWindow;

        ControlsPanel.Visibility = showBottom ? Visibility.Visible : Visibility.Collapsed;
        ControlsPanel.CornerRadius = new CornerRadius(0);
        ControlsPanel.BorderThickness = new Thickness(0, 1, 0, 0);

        var videoRow = showTop ? 1 : 0;
        var videoRowSpan = RootGrid.RowDefinitions.Count - (showTop ? 1 : 0) - (showBottom ? 1 : 0);

        Grid.SetRow(VideoPanel, videoRow);
        Grid.SetRowSpan(VideoPanel, videoRowSpan);
        VideoRow.Height = new GridLength(1, GridUnitType.Star);
        VideoPanel.Margin = new Thickness(0);
        VideoPanel.CornerRadius = new CornerRadius(0);
    }

    private void OnFullscreenHoverTimerTick(object? sender, EventArgs e)
    {
        if (!_isFullscreen || !IsVisible || WindowState == WindowState.Minimized)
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

        var nextTopHovered = isInsideWindow &&
            (_isTopPanelHovered ? localPos.Y <= topHideLimit : localPos.Y <= TopHoverTriggerHeight);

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
            ApplyPlayerChromeLayout();
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && (_isTopPanelHovered || _isBottomPanelHovered))
        {
            _isTopPanelHovered = false;
            _isBottomPanelHovered = false;
            ApplyPlayerChromeLayout();
        }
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

    private void ApplyDebugWindowState(bool isDebugVisible)
    {
        if (!isDebugVisible)
        {
            var window = _debugWindow;
            _debugWindow = null;
            window?.Close();
            return;
        }

        if (_debugWindow is not null)
        {
            if (!_debugWindow.IsVisible)
                _debugWindow.Show();

            _debugWindow.Activate();
            return;
        }

        _debugWindow = new DebugWindow
        {
            Owner = this,
            DataContext = DataContext
        };
        _debugWindow.Closed += OnDebugWindowClosed;
        _debugWindow.Show();
    }

    private void OnDebugWindowClosed(object? sender, EventArgs e)
    {
        if (_debugWindow is not null)
            _debugWindow.Closed -= OnDebugWindowClosed;

        _debugWindow = null;

        if (DataContext is MainViewModel vm && vm.IsDebugVisible)
            vm.IsDebugVisible = false;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _fullscreenHoverTimer.Stop();
        _shortcutOsdTimer.Stop();
        var window = _debugWindow;
        _debugWindow = null;
        window?.Close();
    }
}
