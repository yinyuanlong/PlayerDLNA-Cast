using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibVLCSharp.Shared;
using PlayerDlna.AirPlay;
using PlayerDlna.Dlna;
using PlayerDlna.Playback;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace PlayerDlna.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly DmrDevice _device;
    private readonly VlcPlayerHost _playerHost;
    private readonly AirPlaySidecarService _airPlaySidecar;
    private readonly AudioSaveService _audioSaveService;
    private readonly AppSettingsStore _settingsStore;
    private readonly Func<bool> _toggleFullscreen;
    private AirPlayActionKind _airPlayActionKind = AirPlayActionKind.None;
    private AudioSaveWindow? _audioSaveWindow;

    [ObservableProperty] private string _deviceName = "";
    [ObservableProperty] private string _deviceStatus = UiText.NotStarted;
    [ObservableProperty] private string _currentUri = "";
    [ObservableProperty] private string _metaData = "";
    [ObservableProperty] private ObservableCollection<string> _logMessages = [];
    [ObservableProperty] private MediaPlayer? _mediaPlayer;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private bool _isEmptyScreen = true;
    [ObservableProperty] private bool _isDebugVisible;
    [ObservableProperty] private string _playbackDiagnostics = "";
    [ObservableProperty] private string _playbackTimeText = "0:00:00 / 0:00:00";
    [ObservableProperty] private double _playbackPositionMs;
    [ObservableProperty] private double _playbackDurationMs = 1;
    [ObservableProperty] private bool _isSeekable;
    [ObservableProperty] private bool _canSeek;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private string _volumeText = "50%";
    [ObservableProperty] private string _airPlayStatus = UiText.NotStarted;
    [ObservableProperty] private string _airPlayName = "";
    [ObservableProperty] private string _airPlayExecutablePath = "";
    [ObservableProperty] private string _airPlayArguments = "";
    [ObservableProperty] private string _airPlayActionFeedback = UiText.AirPlayControlsAvailable;
    [ObservableProperty] private bool _isAirPlayAvailable;
    [ObservableProperty] private bool _canSaveAudio;
    [ObservableProperty] private string _saveAudioStatus = UiText.AudioSaveUnavailable;

    private bool _isPlaybackSeekDragging;
    private bool _isPlaybackSeekPending;
    private bool _isShortcutSeeking;
    private long _shortcutSeekTargetMs;
    private long _shortcutSeekCumulativeDeltaMs;
    private DateTime _lastShortcutSeekCompletedUtc = DateTime.MinValue;
    private readonly object _shortcutSeekLock = new();
    private long? _queuedShortcutSeekTargetMs;
    private bool _isShortcutSeekWorkerRunning;
    private bool _bonjourPromptAccepted;

    public MainViewModel(
        DmrDevice device,
        VlcPlayerHost playerHost,
        AirPlaySidecarService airPlaySidecar,
        AudioSaveService audioSaveService,
        AppSettingsStore settingsStore,
        Func<bool> toggleFullscreen)
    {
        _device = device;
        _playerHost = playerHost;
        _airPlaySidecar = airPlaySidecar;
        _audioSaveService = audioSaveService;
        _settingsStore = settingsStore;
        _settingsStore.SetLogger(OnLog);
        _toggleFullscreen = toggleFullscreen;

        _device.Log += OnLog;
        _device.UriReceived += OnUriReceived;
        _device.TransportStateChanged += OnTransportStateChanged;
        _device.ServiceStateChanged += OnDeviceServiceStateChanged;
        _playerHost.Log += OnLog;
        _playerHost.PlaybackStateChanged += OnPlaybackStateChanged;
        _playerHost.DiagnosticsUpdated += OnDiagnosticsUpdated;
        _playerHost.ProgressUpdated += OnProgressUpdated;
        _playerHost.VolumeChanged += OnVolumeChangedFromPlayer;
        _playerHost.VideoActiveChanged += OnVideoActiveChanged;
        _airPlaySidecar.Log += OnLog;
        _airPlaySidecar.StatusChanged += HandleAirPlayStatusChanged;

        DeviceName = _device.FriendlyName;
        MediaPlayer = _playerHost.MediaPlayer;
        PlaybackDiagnostics = UiText.FormatPlaybackDiagnostics(_playerHost.LastDiagnostics);
        PlaybackTimeText = $"{_playerHost.LastProgress.PositionText} / {_playerHost.LastProgress.DurationText}";
        PlaybackDurationMs = Math.Max(_playerHost.LastProgress.DurationMs, 1);
        PlaybackPositionMs = Math.Min(_playerHost.LastProgress.PositionMs, PlaybackDurationMs);
        IsSeekable = _playerHost.LastProgress.IsSeekable;
        CanSeek = _playerHost.LastProgress.IsSeekable && _playerHost.LastProgress.DurationMs > 0;
        Volume = _playerHost.Volume;
        VolumeText = $"{Volume}%";
        AirPlayStatus = UiText.LocalizeAirPlayStatus(_airPlaySidecar.Status);
        AirPlayName = _airPlaySidecar.FriendlyName;
        AirPlayExecutablePath = _airPlaySidecar.ExecutablePath ?? UiText.NotFound;
        AirPlayArguments = _airPlaySidecar.ExtraArguments.Count == 0
            ? "-n " + _airPlaySidecar.FriendlyName
            : "-n " + _airPlaySidecar.FriendlyName + " " + string.Join(' ', _airPlaySidecar.ExtraArguments);
        IsAirPlayAvailable = _airPlaySidecar.IsAvailable;
        IsEmptyScreen = !_playerHost.HasActiveVideo;
        UpdateCanSaveAudio();
    }

    public void Start()
    {
        DeviceStatus = UiText.StartingServices;
        _ = InitializePlayerAsync();
        _ = StartNetworkServicesAsync();
    }

    private async Task InitializePlayerAsync()
    {
        try
        {
            var player = await _playerHost.InitializeAsync().ConfigureAwait(false);
            Dispatch(() =>
            {
                MediaPlayer = player;
                if (IsFullscreen)
                {
                    try
                    {
                        player.Fullscreen = true;
                    }
                    catch
                    {
                    }
                }
            });
        }
        catch (Exception ex)
        {
            OnLog($"VLC initialization failed: {ex.Message}");
        }
    }

    private async Task StartNetworkServicesAsync()
    {
        var deviceTask = Task.Run(() =>
        {
            try
            {
                _device.Start();
            }
            catch (Exception ex)
            {
                Dispatch(() => DeviceStatus = UiText.StartFailed);
                OnLog($"Start failed: {ex.Message}");
            }
        });

        var airPlayTask = Task.Run(() => StartAirPlaySidecar());

        await Task.WhenAll(deviceTask, airPlayTask).ConfigureAwait(false);
    }

    [RelayCommand]
    private void Play()
    {
        _playerHost.ResumeOrReplay();
    }

    [RelayCommand]
    private void Pause()
    {
        _playerHost.Pause();
    }

    [RelayCommand]
    private void Stop()
    {
        _playerHost.Stop();
    }

    [RelayCommand]
    private void ToggleFullscreen()
    {
        IsFullscreen = _toggleFullscreen();
    }

    [RelayCommand(CanExecute = nameof(CanOpenSaveAudio))]
    private void OpenSaveAudio()
    {
        if (string.IsNullOrWhiteSpace(_playerHost.CurrentUrl) || !CanSaveAudio)
            return;

        if (_audioSaveWindow is { IsVisible: true })
        {
            _audioSaveWindow.Activate();
            return;
        }

        var settings = _settingsStore.Load();
        var directory = !string.IsNullOrWhiteSpace(settings.LastAudioSaveDirectory) &&
                        System.IO.Directory.Exists(settings.LastAudioSaveDirectory)
            ? settings.LastAudioSaveDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        _audioSaveWindow = new AudioSaveWindow(new AudioSaveWindowViewModel(
            _audioSaveService,
            _settingsStore,
            _playerHost.CurrentUrl,
            directory,
            _playerHost.LastProgress.DurationMs))
        {
            Owner = Application.Current?.MainWindow
        };

        _audioSaveWindow.Closed += OnAudioSaveWindowClosed;
        _audioSaveWindow.Show();
    }

    private void OnAudioSaveWindowClosed(object? sender, EventArgs e)
    {
        if (_audioSaveWindow is not null)
            _audioSaveWindow.Closed -= OnAudioSaveWindowClosed;

        _audioSaveWindow = null;
    }

    [RelayCommand]
    private void StartAirPlay()
    {
        _airPlayActionKind = AirPlayActionKind.Start;
        AirPlayActionFeedback = UiText.StartAirPlayRequested;
        StartAirPlaySidecar(updateActionFeedback: true);
    }

    [RelayCommand]
    private void StopAirPlay()
    {
        _airPlayActionKind = AirPlayActionKind.Stop;
        AirPlayActionFeedback = UiText.StopAirPlayRequested;
        _airPlaySidecar.Stop();
        AirPlayActionFeedback = UiText.StopAirPlayRequestedWithStatus(AirPlayStatus);
    }

    partial void OnVolumeChanged(double value)
    {
        var bounded = Math.Clamp((int)Math.Round(value), 0, 100);
        VolumeText = $"{bounded}%";
    }

    partial void OnPlaybackPositionMsChanged(double value)
    {
        if (!_isPlaybackSeekDragging)
            return;

        var position = Math.Clamp((long)Math.Round(value), 0, (long)Math.Max(PlaybackDurationMs, 0));
        PlaybackTimeText =
            $"{PlaybackProgressSnapshot.FormatMilliseconds(position)} / {PlaybackProgressSnapshot.FormatMilliseconds((long)PlaybackDurationMs)}";
    }

    private void OnUriReceived(string uri, string meta)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            CurrentUri = uri;
            MetaData = meta;
            DeviceStatus = UiText.StreamUrlReceived;
            CanSaveAudio = false;
            SaveAudioStatus = UiText.AudioSaveUnavailable;
            ResetShortcutSeekState();
        });

        try
        {
            _playerHost.Play(uri, meta);
            Application.Current?.Dispatcher.Invoke(UpdateCanSaveAudio);
        }
        catch (Exception ex)
        {
            OnLog($"Auto play failed: {ex.Message}");
        }
    }

    private void OnTransportStateChanged(string state)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var nextStatus = state switch
            {
                "PLAYING" => UiText.Playing,
                "STOPPED" => string.IsNullOrEmpty(CurrentUri) ? UiText.WaitingForConnection : UiText.Stopped,
                "PAUSED_PLAYBACK" => UiText.Paused,
                "NO_MEDIA_PRESENT" => UiText.WaitingForConnection,
                _ => state
            };
            DeviceStatus = nextStatus;
        });
    }

    private void OnDeviceServiceStateChanged(DmrServiceState state)
    {
        Dispatch(() =>
        {
            if (state == DmrServiceState.WaitingForNetwork)
            {
                DeviceStatus = UiText.WaitingForNetwork;
            }
            else if (state == DmrServiceState.Ready && !_playerHost.IsPlaying && !_playerHost.IsPaused)
            {
                DeviceStatus = UiText.WaitingForConnection;
            }
        });
    }

    private void OnPlaybackStateChanged(PlayerPlaybackState state)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var nextStatus = state switch
            {
                PlayerPlaybackState.Opening => UiText.Opening,
                PlayerPlaybackState.Buffering => UiText.Buffering,
                PlayerPlaybackState.Playing => UiText.Playing,
                PlayerPlaybackState.Paused => UiText.Paused,
                PlayerPlaybackState.Stopped => string.IsNullOrEmpty(CurrentUri) ? UiText.WaitingForConnection : UiText.Stopped,
                PlayerPlaybackState.Ended => UiText.Ended,
                PlayerPlaybackState.Error => UiText.PlaybackError,
                _ => DeviceStatus
            };
            DeviceStatus = nextStatus;
        });
    }

    private void OnDeviceServiceStateChanged(DmrServiceState state)
    {
        Dispatch(() =>
        {
            if (state == DmrServiceState.WaitingForNetwork)
            {
                DeviceStatus = UiText.WaitingForNetwork;
            }
            else if (state == DmrServiceState.Ready && !_playerHost.IsPlaying && !_playerHost.IsPaused)
            {
                DeviceStatus = UiText.WaitingForConnection;
            }
        });
    }

    private void OnVideoActiveChanged(bool hasActiveVideo)
    {
        if (Application.Current?.Dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false } dispatcher)
        {
            dispatcher.BeginInvoke(() =>
            {
                IsEmptyScreen = !hasActiveVideo;
            });
        }
    }

    private void OnDiagnosticsUpdated(PlaybackDiagnosticsSnapshot snapshot)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            PlaybackDiagnostics = UiText.FormatPlaybackDiagnostics(snapshot);
        });
    }

    private void OnProgressUpdated(PlaybackProgressSnapshot snapshot)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            PlaybackTimeText = $"{snapshot.PositionText} / {snapshot.DurationText}";
            PlaybackDurationMs = Math.Max(snapshot.DurationMs, 1);
            IsSeekable = snapshot.IsSeekable;
            CanSeek = snapshot.IsSeekable && snapshot.DurationMs > 0;

            if (!_isPlaybackSeekDragging && !_isShortcutSeeking && !_isShortcutSeekWorkerRunning)
                PlaybackPositionMs = Math.Min(Math.Max(snapshot.PositionMs, 0), PlaybackDurationMs);

            UpdateCanSaveAudio();
        });
    }

    private bool CanOpenSaveAudio()
    {
        return CanSaveAudio;
    }

    private void UpdateCanSaveAudio()
    {
        CanSaveAudio = _playerHost.CanSaveAudio && !string.IsNullOrWhiteSpace(_playerHost.CurrentUrl);
        SaveAudioStatus = CanSaveAudio ? UiText.ReadyToSaveAudio : UiText.AudioSaveUnavailable;
        OpenSaveAudioCommand.NotifyCanExecuteChanged();
    }

    private void HandleAirPlayStatusChanged(string status)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            AirPlayStatus = UiText.LocalizeAirPlayStatus(status);
            if (_airPlayActionKind == AirPlayActionKind.Start)
                AirPlayActionFeedback = UiText.StartAirPlayRequestedWithStatus(AirPlayStatus);
            else if (_airPlayActionKind == AirPlayActionKind.Stop)
                AirPlayActionFeedback = UiText.StopAirPlayRequestedWithStatus(AirPlayStatus);
        });
    }

    private void OnVolumeChangedFromPlayer(int volume)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var volumeDouble = (double)volume;
            if (Math.Abs(Volume - volumeDouble) > 0.001)
                Volume = volumeDouble;

            VolumeText = $"{volume}%";
        });
    }

    private void OnLog(string message)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            LogMessages.Add(message);
            if (LogMessages.Count > 500)
                LogMessages.RemoveAt(0);
        });
    }

    public void CommitVolumeChange()
    {
        var bounded = _playerHost.SetVolume((int)Math.Round(Volume));
        var boundedDouble = (double)bounded;
        if (Math.Abs(boundedDouble - Volume) > 0.001)
            Volume = boundedDouble;

        VolumeText = $"{bounded}%";
    }

    public void BeginPlaybackSeek()
    {
        if (CanSeek)
        {
            ResetShortcutSeekState();
            _isPlaybackSeekDragging = true;
        }
    }

    public ShortcutFeedback TogglePlayPauseByShortcut()
    {
        if (!_playerHost.HasMedia)
            return new ShortcutFeedback("\uE7BA", UiText.OsdNoMedia);

        if (_playerHost.IsPlaying)
        {
            _playerHost.Pause();
            return new ShortcutFeedback("\uE769", UiText.OsdPaused);
        }

        _playerHost.ResumeOrReplay();
        return new ShortcutFeedback("\uE768", UiText.OsdPlaying);
    }

    public ShortcutFeedback StepSeekByShortcut(int direction)
    {
        const long stepMs = 10_000;
        var icon = direction >= 0 ? "\uE72A" : "\uE72B";

        if (!_playerHost.HasMedia)
            return new ShortcutFeedback("\uE7BA", UiText.OsdNoMedia);

        if (!CanSeek)
            return new ShortcutFeedback("\uE7BA", UiText.OsdSeekUnsupported);

        var durationMs = (long)Math.Max(PlaybackDurationMs, 0);
        var durationText = PlaybackProgressSnapshot.FormatMilliseconds(durationMs);
        var continueStreak = _isShortcutSeeking ||
                             (DateTime.UtcNow - _lastShortcutSeekCompletedUtc).TotalMilliseconds <= 750;

        var basePositionMs = continueStreak
            ? _shortcutSeekTargetMs
            : Math.Clamp((long)Math.Round(PlaybackPositionMs), 0, durationMs);

        if (!continueStreak)
            _shortcutSeekCumulativeDeltaMs = 0;

        _isShortcutSeeking = true;

        var nextTargetMs = Math.Clamp(basePositionMs + direction * stepMs, 0, durationMs);
        var actualStepMs = nextTargetMs - basePositionMs;
        _shortcutSeekTargetMs = nextTargetMs;
        _shortcutSeekCumulativeDeltaMs += actualStepMs;

        var positionText = PlaybackProgressSnapshot.FormatMilliseconds(nextTargetMs);
        PlaybackPositionMs = nextTargetMs;
        PlaybackTimeText = $"{positionText} / {durationText}";

        if (actualStepMs != 0)
            EnqueueShortcutSeek(nextTargetMs);

        if (actualStepMs == 0)
        {
            return nextTargetMs <= 0
                ? new ShortcutFeedback(icon, UiText.OsdAtStart)
                : new ShortcutFeedback(icon, UiText.OsdAtEnd(durationText));
        }

        var cumulativeSeconds = (long)Math.Round(Math.Abs(_shortcutSeekCumulativeDeltaMs) / 1000.0);
        if (cumulativeSeconds == 0)
            cumulativeSeconds = 10;

        var message = _shortcutSeekCumulativeDeltaMs >= 0
            ? UiText.OsdSeekForward(cumulativeSeconds, positionText, durationText)
            : UiText.OsdSeekBackward(cumulativeSeconds, positionText, durationText);

        return new ShortcutFeedback(icon, message);
    }

    public void EndShortcutSeek()
    {
        if (!_isShortcutSeeking)
            return;

        _isShortcutSeeking = false;
        _lastShortcutSeekCompletedUtc = DateTime.UtcNow;
    }

    public ShortcutFeedback StepVolumeByShortcut(int deltaPercent)
    {
        var current = (int)Math.Round(Volume);
        var target = Math.Clamp(current + deltaPercent, 0, 100);
        var applied = _playerHost.SetVolume(target);
        var appliedDouble = (double)applied;
        if (Math.Abs(appliedDouble - Volume) > 0.001)
            Volume = appliedDouble;

        VolumeText = $"{applied}%";

        var icon = applied == 0 ? "\uE74F" : "\uE767";
        return new ShortcutFeedback(icon, UiText.OsdVolume(applied));
    }

    private void ResetShortcutSeekState()
    {
        _isShortcutSeeking = false;
        _shortcutSeekCumulativeDeltaMs = 0;
        _lastShortcutSeekCompletedUtc = DateTime.MinValue;
    }

    private void EnqueueShortcutSeek(long targetMs)
    {
        lock (_shortcutSeekLock)
        {
            _queuedShortcutSeekTargetMs = targetMs;
            if (_isShortcutSeekWorkerRunning)
                return;

            _isShortcutSeekWorkerRunning = true;
        }

        _ = Task.Run(() =>
        {
            while (true)
            {
                long nextTarget;
                lock (_shortcutSeekLock)
                {
                    if (_queuedShortcutSeekTargetMs is not { } pending)
                    {
                        _isShortcutSeekWorkerRunning = false;
                        break;
                    }

                    nextTarget = pending;
                    _queuedShortcutSeekTargetMs = null;
                }

                try
                {
                    _playerHost.SeekTo(nextTarget);
                }
                catch (Exception ex)
                {
                    OnLog($"Shortcut seek failed: {ex.Message}");
                }
            }
        });
    }

    public void CommitPlaybackSeek()
    {
        if (!_isPlaybackSeekDragging)
            return;

        var target = Math.Clamp((long)Math.Round(PlaybackPositionMs), 0, (long)Math.Max(PlaybackDurationMs, 0));
        _isPlaybackSeekDragging = false;

        if (!CanSeek || _isPlaybackSeekPending)
            return;

        _isPlaybackSeekPending = true;
        _ = Task.Run(() =>
        {
            var handled = false;
            Exception? error = null;

            try
            {
                handled = _playerHost.SeekTo(target);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _isPlaybackSeekPending = false;

                if (error is not null)
                    OnLog($"Seek failed: {error.Message}");
                else if (!handled)
                    OnLog($"Seek ignored: {PlaybackProgressSnapshot.FormatMilliseconds(target)}");
            });
        });
    }

    private void StartAirPlaySidecar(bool updateActionFeedback = false)
    {
        try
        {
            if (!_airPlaySidecar.IsAvailable)
            {
                Dispatch(() =>
                {
                    AirPlayStatus = UiText.Unavailable;
                    if (updateActionFeedback)
                        AirPlayActionFeedback = UiText.AirPlayUnavailable("complete uxplay runtime");
                });
                OnLog("AirPlay sidecar unavailable: complete UxPlay runtime was not found.");
                return;
            }

            if (!EnsureBonjourServiceForAirPlay(updateActionFeedback))
                return;

            _airPlaySidecar.Start();
            if (updateActionFeedback)
            {
                Dispatch(() =>
                {
                    AirPlayActionFeedback = _airPlaySidecar.IsAvailable
                        ? UiText.StartAirPlayRequestedWithStatus(UiText.LocalizeAirPlayStatus(_airPlaySidecar.Status))
                        : UiText.AirPlayUnavailable("uxplay-windows.exe");
                });
            }
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                AirPlayStatus = UiText.StartFailed;
                if (updateActionFeedback)
                    AirPlayActionFeedback = UiText.StartAirPlayFailed(ex.Message);
            });
            OnLog($"AirPlay start failed: {ex.Message}");
        }
    }

    private bool EnsureBonjourServiceForAirPlay(bool updateActionFeedback)
    {
        if (_bonjourPromptAccepted || BonjourServiceStatus.GetState() == BonjourServiceState.Running)
            return true;

        var result = DispatchInvoke(() => MessageBox.Show(
            Application.Current?.MainWindow,
            UiText.BonjourServiceRequiredMessage,
            UiText.BonjourServiceRequiredTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Information));

        if (result == MessageBoxResult.Yes)
        {
            _bonjourPromptAccepted = true;
            return true;
        }

        Dispatch(() =>
        {
            AirPlayStatus = UiText.BonjourServiceRequiredStatus;
            if (updateActionFeedback)
                AirPlayActionFeedback = UiText.BonjourServiceSkipped;
        });
        OnLog("AirPlay start skipped: Bonjour/mDNS service is required.");
        return false;
    }

    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    private static T? DispatchInvoke<T>(Func<T> func)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return default;

        return dispatcher.CheckAccess() ? func() : dispatcher.Invoke(func);
    }

}

internal enum AirPlayActionKind
{
    None,
    Start,
    Stop
}

public readonly record struct ShortcutFeedback(string IconGlyph, string Message);
