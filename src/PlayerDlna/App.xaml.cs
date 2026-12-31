using System.Globalization;
using System.Windows;
using PlayerDlna.AirPlay;
using PlayerDlna.Dlna;
using PlayerDlna.Playback;
using PlayerDlna.ViewModels;
using Application = System.Windows.Application;

namespace PlayerDlna;

public partial class App : Application
{
    private const int MaxUiExceptionsPerMinute = 20;

    private DmrDevice? _device;
    private VlcPlayerHost? _playerHost;
    private AirPlaySidecarService? _airPlaySidecar;
    private AudioSaveService? _audioSaveService;
    private AppSettingsStore? _settingsStore;
    private FileLog? _fileLog;
    private SingleInstanceGuard? _singleInstance;
    private readonly Queue<DateTime> _uiExceptionTimes = new();
    private readonly object _volumeSaveLock = new();
    private CancellationTokenSource? _volumeSaveCts;
    private int? _pendingVolumeSave;
    private int _isExiting;
    private int _exitCleanupCompleted;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!SingleInstanceGuard.TryAcquire(OnActivationRequested, out _singleInstance))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);

        var diagnostics = DiagnosticsOptions.FromStartupArgs(e.Args);
        _fileLog = diagnostics.EnableFileLog ? new FileLog() : null;
        WriteLog($"PlayerDlna {ApplicationInfo.Version} starting on {Environment.OSVersion} (args: {string.Join(' ', e.Args)})");
        InstallCrashHandling();

        _settingsStore = new AppSettingsStore(WriteLog);
        var initialSettings = _settingsStore.Load();

        _device = new DmrDevice(diagnostics: diagnostics);
        _playerHost = new VlcPlayerHost(initialSettings.Volume);
        _playerHost.UpdatePlaybackProfile(AppSettingsStore.ParsePlaybackProfile(initialSettings.PlaybackProfile));
        _ = _playerHost.InitializeAsync();
        _airPlaySidecar = new AirPlaySidecarService();
        _audioSaveService = new AudioSaveService(WriteLog);

        if (_fileLog is not null)
        {
            _device.Log += WriteLog;
            _playerHost.Log += WriteLog;
            _airPlaySidecar.Log += WriteLog;
        }
        _playerHost.ProgressUpdated += snapshot => _device.UpdatePlaybackProgress(snapshot);

        // The player is the single source of truth: its state is mirrored into the UPnP transport
        // state, and a failed playback is reported as an error to the controller.
        _device.TransportStateSource = () => MapTransportState(_playerHost.State);
        _playerHost.PlaybackStateChanged += state => _device.UpdateTransportState(
            MapTransportState(state),
            state == PlayerPlaybackState.Error ? "ERROR_OCCURRED" : "OK");
        _playerHost.VolumeChanged += volume =>
        {
            _device.UpdateVolume(volume);
            ScheduleVolumeSave(volume);
        };
        _device.UpdateVolume(_playerHost.Volume);

        _device.PlayRequested += () => _playerHost.Play();
        _device.PauseRequested += () => _playerHost.Pause();
        _device.StopRequested += () => _playerHost.Stop();
        _device.SeekRequested += (_, target) => TrySeekToTarget(target);
        _device.VolumeRequested += volume => TrySetVolume(volume);
        _device.MuteRequested += muted => TrySetMute(muted);

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Log = WriteLog;
        var viewModel = new MainViewModel(
            _device,
            _playerHost,
            _airPlaySidecar,
            _audioSaveService,
            _settingsStore,
            mainWindow.ToggleFullscreen);

        mainWindow.DataContext = viewModel;
        viewModel.Diagnostics = new DiagnosticsViewModel(_device, _playerHost, _settingsStore, _fileLog, WriteLog);
        viewModel.Settings = new SettingsViewModel(_playerHost, _settingsStore);
        mainWindow.SetTrayMode(initialSettings.TrayMode);
        viewModel.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.TrayModeEnabled))
                mainWindow.SetTrayMode(viewModel.Settings.TrayModeEnabled);
        };
        viewModel.IsFullscreen = mainWindow.ToggleFullscreen();

        // Tray mode: stay in the tray at startup; the window appears when a cast starts playing.
        if (!initialSettings.TrayMode)
            mainWindow.Show();

        viewModel.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        BeginExitWatchdog();
        FlushPendingVolumeSave();

        _playerHost?.Dispose();
        _airPlaySidecar?.Dispose();
        _device?.Dispose();
        _fileLog?.Dispose();
        _singleInstance?.Dispose();
        Interlocked.Exchange(ref _exitCleanupCompleted, 1);

        base.OnExit(e);
    }

    private void ScheduleVolumeSave(int volume)
    {
        CancellationToken token;
        lock (_volumeSaveLock)
        {
            _pendingVolumeSave = Math.Clamp(volume, 0, 100);
            _volumeSaveCts?.Cancel();
            _volumeSaveCts?.Dispose();
            _volumeSaveCts = new CancellationTokenSource();
            token = _volumeSaveCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            FlushPendingVolumeSave(token);
        });
    }

    private void FlushPendingVolumeSave(CancellationToken? expectedToken = null)
    {
        int? volumeToSave;
        lock (_volumeSaveLock)
        {
            if (expectedToken is { } token && token.IsCancellationRequested)
                return;

            volumeToSave = _pendingVolumeSave;
            _pendingVolumeSave = null;
            if (expectedToken is null)
            {
                _volumeSaveCts?.Cancel();
                _volumeSaveCts?.Dispose();
                _volumeSaveCts = null;
            }
        }

        if (volumeToSave is { } vol)
            _settingsStore?.Update(s => s.Volume = vol);
    }

    private void OnActivationRequested()
    {
        Dispatcher.BeginInvoke(new Action(() => (MainWindow as MainWindow)?.ActivateFromBackground()));
    }

    // Keeps the receiver alive: an exception in a UI operation is logged and swallowed. Only when
    // they arrive in a storm is the app allowed to terminate, because then the UI is broken beyond
    // repair and the crash restart takes over.
    private void InstallCrashHandling()
    {
        CrashGuard.Install(WriteLog, () =>
        {
            var guard = _singleInstance;
            _singleInstance = null;
            guard?.Dispose();
        });

        DispatcherUnhandledException += (_, e) =>
        {
            try
            {
                WriteLog($"UNHANDLED UI EXCEPTION: {e.Exception}");
            }
            catch
            {
            }

            var now = DateTime.UtcNow;
            lock (_uiExceptionTimes)
            {
                while (_uiExceptionTimes.Count > 0 && now - _uiExceptionTimes.Peek() > TimeSpan.FromMinutes(1))
                    _uiExceptionTimes.Dequeue();

                _uiExceptionTimes.Enqueue(now);
                e.Handled = _uiExceptionTimes.Count <= MaxUiExceptionsPerMinute;
            }
        };
    }

    private void BeginExitWatchdog()
    {
        if (Interlocked.Exchange(ref _isExiting, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (Volatile.Read(ref _exitCleanupCompleted) == 0)
                Environment.Exit(0);
        });
    }

    private void WriteLog(string message)
    {
        _fileLog?.Write(message);
    }

    private bool TrySeekToTarget(string target)
    {
        if (_playerHost is null)
            return false;

        if (!TryParseUpnpTime(target, out var milliseconds))
            return false;

        return _playerHost.SeekTo(milliseconds);
    }

    private static bool TryParseUpnpTime(string value, out long milliseconds)
    {
        milliseconds = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var parts = value.Split(':');
        if (parts.Length != 3)
            return false;

        if (!int.TryParse(parts[0], out var hours) ||
            !int.TryParse(parts[1], out var minutes))
            return false;

        // Controllers send UPnP times as H:MM:SS with a dot as decimal separator regardless of the
        // local culture, so the seconds must not be parsed with the system's number format.
        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            return false;

        milliseconds = (long)TimeSpan.FromHours(hours).TotalMilliseconds
            + (long)TimeSpan.FromMinutes(minutes).TotalMilliseconds
            + (long)TimeSpan.FromSeconds(seconds).TotalMilliseconds;

        return true;
    }

    private static string MapTransportState(PlayerPlaybackState state)
    {
        return state switch
        {
            PlayerPlaybackState.Opening => "TRANSITIONING",
            PlayerPlaybackState.Buffering => "TRANSITIONING",
            PlayerPlaybackState.Playing => "PLAYING",
            PlayerPlaybackState.Paused => "PAUSED_PLAYBACK",
            PlayerPlaybackState.Stopped => "STOPPED",
            PlayerPlaybackState.Ended => "STOPPED",
            PlayerPlaybackState.Error => "STOPPED",
            _ => "STOPPED"
        };
    }

    private bool TrySetVolume(int volume)
    {
        if (_playerHost is null)
            return false;

        return _playerHost.SetVolume(volume) == Math.Clamp(volume, 0, 100);
    }

    private bool TrySetMute(bool muted)
    {
        if (_playerHost is null)
            return false;

        if (!_playerHost.SetMute(muted))
            return false;

        _device?.UpdateMute(muted);
        return true;
    }
}
