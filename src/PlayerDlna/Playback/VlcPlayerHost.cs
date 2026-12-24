using LibVLCSharp.Shared;

namespace PlayerDlna.Playback;

public sealed class VlcPlayerHost : IDisposable
{
    private readonly object _initLock = new();
    private readonly System.Timers.Timer _diagnosticsTimer;
    private readonly object _diagnosticsLock = new();
    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;
    private Task<MediaPlayer>? _initializeTask;
    private int _disposed;
    private int _volume = 80;
    private PlaybackDiagnosticsSnapshot _lastDiagnostics = PlaybackDiagnosticsSnapshot.Empty;
    private PlaybackProgressSnapshot _lastProgress = PlaybackProgressSnapshot.Empty;
    private string? _currentUrl;
    private string? _currentMetaData;
    private string? _currentPlaybackUrl;
    private bool _canSaveAudio;
    private PlaybackProfile _playbackProfile = PlaybackProfile.StableContinuous;
    private FfmpegRelaySession? _relaySession;
    private bool _hasLoggedSeekability;
    private PlayerPlaybackState _playbackState = PlayerPlaybackState.Idle;
    private bool _replayAfterStop;
    private string? _pendingReplayUrl;
    private string? _pendingReplayMetaData;
    private bool _stopAfterEndInProgress;
    private bool _stoppedAfterEnd;
    private int _playbackOperationVersion;
    private int _hasActiveVideo;

    public event Action<string>? Log;
    public event Action<PlayerPlaybackState>? PlaybackStateChanged;
    public event Action<PlaybackDiagnosticsSnapshot>? DiagnosticsUpdated;
    public event Action<PlaybackProgressSnapshot>? ProgressUpdated;
    public event Action<int>? VolumeChanged;
    public event Action<bool>? VideoActiveChanged;

    public MediaPlayer? MediaPlayer => Volatile.Read(ref _mediaPlayer);
    public bool IsPlaying => Volatile.Read(ref _mediaPlayer)?.IsPlaying == true;
    public bool IsPaused => Volatile.Read(ref _mediaPlayer) is { IsPlaying: false, CanPause: true } && HasMedia;
    public bool HasMedia => !string.IsNullOrWhiteSpace(_currentUrl);
    public bool HasActiveVideo => Volatile.Read(ref _hasActiveVideo) == 1;
    public string? CurrentUrl => _currentUrl;
    public string? CurrentPlaybackUrl => _currentPlaybackUrl;
    public bool CanSaveAudio => _canSaveAudio;
    public PlaybackProfile PlaybackProfile => _playbackProfile;
    public PlaybackDiagnosticsSnapshot LastDiagnostics => _lastDiagnostics;
    public PlaybackProgressSnapshot LastProgress => _lastProgress;
    public int Volume => _volume;

    public VlcPlayerHost()
    {
        _diagnosticsTimer = new System.Timers.Timer(1000)
        {
            AutoReset = true,
            Enabled = false
        };
        _diagnosticsTimer.Elapsed += (_, _) => SampleDiagnostics();
    }

    public Task<MediaPlayer> InitializeAsync()
    {
        lock (_initLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            return _initializeTask ??= Task.Run(InitializeCore);
        }
    }

    private MediaPlayer EnsureInitialized()
    {
        return InitializeAsync().GetAwaiter().GetResult();
    }

    private MediaPlayer InitializeCore()
    {
        Core.Initialize();

        var libVlc = new LibVLC(
            "--input-repeat=0",
            "--file-caching=1500");

        var mediaPlayer = new MediaPlayer(libVlc)
        {
            Volume = _volume
        };

        mediaPlayer.Vout += (_, e) => UpdateHasActiveVideo(e.Count > 0);
        mediaPlayer.EncounteredError += (_, _) =>
        {
            Log?.Invoke("VLC playback error");
            UpdateHasActiveVideo(false);
            PublishPlaybackState(PlayerPlaybackState.Error);
            ResetDiagnostics();
        };
        mediaPlayer.Opening += (_, _) =>
        {
            Log?.Invoke("VLC opening stream");
            UpdateHasActiveVideo(false);
            PublishPlaybackState(PlayerPlaybackState.Opening);
            ResetDiagnostics();
        };
        mediaPlayer.Buffering += (_, e) =>
        {
            Log?.Invoke($"VLC buffering {e.Cache:F0}%");
            PublishPlaybackState(PlayerPlaybackState.Buffering);
        };
        mediaPlayer.TimeChanged += (_, e) =>
        {
            PublishProgress(e.Time, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
        };
        mediaPlayer.LengthChanged += (_, e) =>
        {
            PublishProgress(mediaPlayer.Time, e.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
        };
        mediaPlayer.Playing += (_, _) =>
        {
            mediaPlayer.Volume = _volume;
            if (mediaPlayer.VideoTrackCount > 0 || mediaPlayer.VoutCount > 0)
                UpdateHasActiveVideo(true);

            Log?.Invoke("VLC playback started");
            PublishPlaybackState(PlayerPlaybackState.Playing);
            PublishProgress(mediaPlayer.Time, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
            StartDiagnostics();
        };
        mediaPlayer.Paused += (_, _) =>
        {
            Log?.Invoke("VLC paused");
            PublishPlaybackState(PlayerPlaybackState.Paused);
            PublishProgress(mediaPlayer.Time, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
        };
        mediaPlayer.Stopped += (_, _) =>
        {
            UpdateHasActiveVideo(false);
            if (_stopAfterEndInProgress)
            {
                _stopAfterEndInProgress = false;
                _stoppedAfterEnd = true;
                Log?.Invoke("VLC stopped after end and is ready to replay");
                StopDiagnostics();
                ReplayAfterStoppedIfNeeded();
                return;
            }

            _stoppedAfterEnd = false;
            Log?.Invoke("VLC stopped");
            PublishPlaybackState(PlayerPlaybackState.Stopped);
            PublishProgress(0, 0, false, false);
            StopDiagnostics();
            ReplayAfterStoppedIfNeeded();
        };
        mediaPlayer.EndReached += (_, _) =>
        {
            Log?.Invoke("VLC playback ended");
            UpdateHasActiveVideo(false);
            PublishPlaybackState(PlayerPlaybackState.Ended);
            PublishProgress(mediaPlayer.Length, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
            StopDiagnostics();
            ScheduleStopAfterEnd();
        };

        _libVlc = libVlc;
        Volatile.Write(ref _mediaPlayer, mediaPlayer);
        return mediaPlayer;
    }

    public void UpdatePlaybackProfile(PlaybackProfile profile)
    {
        _playbackProfile = profile;
        var options = GetProfileOptions(profile);
        Log?.Invoke($"Updated playback profile: {profile} ({string.Join(", ", options)})");
    }

    public void Play(string url, string? metaData = null)
    {
        Interlocked.Increment(ref _playbackOperationVersion);
        _replayAfterStop = false;
        _pendingReplayUrl = null;
        _pendingReplayMetaData = null;
        _stopAfterEndInProgress = false;
        _stoppedAfterEnd = false;
        _currentUrl = url;
        _currentMetaData = metaData;
        _hasLoggedSeekability = false;
        ResetDiagnostics();
        SelectPlaybackPath(url, metaData);

        var player = EnsureInitialized();
        var libVlc = _libVlc!;

        var playbackUrl = _currentPlaybackUrl ?? url;
        using var media = new Media(libVlc, new Uri(playbackUrl));
        foreach (var option in GetProfileOptions(_playbackProfile))
            media.AddOption(option);

        Log?.Invoke($"VLC source URL: {url}");
        Log?.Invoke($"VLC playback URL: {playbackUrl}");
        Log?.Invoke($"VLC playback profile: {_playbackProfile}");
        UpdateHasActiveVideo(false);
        player.Play(media);
    }

    public void ResumeOrReplay()
    {
        if (IsPaused)
        {
            Volatile.Read(ref _mediaPlayer)?.SetPause(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_currentUrl))
        {
            if (_playbackState is PlayerPlaybackState.Ended or PlayerPlaybackState.Error)
            {
                if (_playbackState == PlayerPlaybackState.Ended && _stoppedAfterEnd)
                {
                    Log?.Invoke("VLC replay starting from prepared stopped state");
                    Play(_currentUrl, _currentMetaData);
                    return;
                }

                _pendingReplayUrl = _currentUrl;
                _pendingReplayMetaData = _currentMetaData;
                _replayAfterStop = true;
                Interlocked.Increment(ref _playbackOperationVersion);
                Log?.Invoke("VLC replay requested after stop");

                try
                {
                    if (Volatile.Read(ref _mediaPlayer) is { } player)
                    {
                        player.Stop();
                        ScheduleReplayFallback();
                    }
                    else
                    {
                        _replayAfterStop = false;
                        Play(_currentUrl, _currentMetaData);
                    }
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"VLC stop before replay failed: {ex.Message}");
                    _replayAfterStop = false;
                    Play(_currentUrl, _currentMetaData);
                }

                return;
            }

            Play(_currentUrl, _currentMetaData);
        }
    }

    private void ScheduleReplayFallback()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            ReplayAfterStoppedIfNeeded();
        });
    }

    private void ScheduleStopAfterEnd()
    {
        var urlAtEnd = _currentUrl;
        var operationVersionAtEnd = Volatile.Read(ref _playbackOperationVersion);

        _ = Task.Run(async () =>
        {
            await Task.Delay(250);

            if (string.IsNullOrWhiteSpace(urlAtEnd) ||
                _currentUrl != urlAtEnd ||
                Volatile.Read(ref _playbackOperationVersion) != operationVersionAtEnd ||
                _playbackState != PlayerPlaybackState.Ended ||
                _stoppedAfterEnd)
            {
                return;
            }

            try
            {
                _stopAfterEndInProgress = true;
                Log?.Invoke("VLC stopping after end to prepare replay");
                Volatile.Read(ref _mediaPlayer)?.Stop();
            }
            catch (Exception ex)
            {
                _stopAfterEndInProgress = false;
                Log?.Invoke($"VLC stop after end failed: {ex.Message}");
            }
        });
    }

    public void Stop()
    {
        Interlocked.Increment(ref _playbackOperationVersion);
        _replayAfterStop = false;
        _pendingReplayUrl = null;
        _pendingReplayMetaData = null;
        _stopAfterEndInProgress = false;
        _stoppedAfterEnd = false;
        UpdateHasActiveVideo(false);
        Volatile.Read(ref _mediaPlayer)?.Stop();
        StopRelay();
    }

    public void Pause()
    {
        if (Volatile.Read(ref _mediaPlayer) is { CanPause: true } player)
            player.SetPause(true);
    }

    public int SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        if (Volatile.Read(ref _mediaPlayer) is { } player)
            player.Volume = _volume;
        VolumeChanged?.Invoke(_volume);
        return _volume;
    }

    public bool SetMute(bool muted)
    {
        var player = EnsureInitialized();
        player.Mute = muted;
        return true;
    }

    public bool SeekTo(long positionMs)
    {
        if (Volatile.Read(ref _mediaPlayer) is not { IsSeekable: true } player || positionMs < 0)
            return false;

        var length = player.Length;
        if (length <= 0)
            return false;

        var bounded = Math.Clamp(positionMs, 0, length);
        player.Time = bounded;
        PublishProgress(player.Time, length, player.IsSeekable, player.CanPause);
        Log?.Invoke($"VLC seek requested: {PlaybackProgressSnapshot.FormatMilliseconds(bounded)}");
        return true;
    }

    public void TogglePause()
    {
        if (!HasMedia)
            return;

        if (IsPlaying)
            Pause();
        else if (IsPaused)
            Volatile.Read(ref _mediaPlayer)?.SetPause(false);
        else
            ResumeOrReplay();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        Task<MediaPlayer>? initTask;
        lock (_initLock)
            initTask = _initializeTask;

        if (initTask is not null && !initTask.IsCompleted)
        {
            try
            {
                initTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }

        try
        {
            Stop();
        }
        catch
        {
        }

        StopDiagnostics();
        _diagnosticsTimer.Dispose();
        Volatile.Read(ref _mediaPlayer)?.Dispose();
        _libVlc?.Dispose();
    }

    private string[] GetProfileOptions(PlaybackProfile profile)
    {
        return profile switch
        {
            PlaybackProfile.StableContinuous =>
            [
                ":network-caching=5000",
                ":live-caching=8000",
                ":http-reconnect=true",
                ":adaptive-use-access=true"
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null)
        };
    }

    private void StartDiagnostics()
    {
        _diagnosticsTimer.Start();
        SampleDiagnostics();
    }

    private void StopDiagnostics()
    {
        _diagnosticsTimer.Stop();
        ResetDiagnostics();
    }

    private void SelectPlaybackPath(string sourceUrl, string? metaData)
    {
        StopRelay();
        PublishProgress(0, 0, false, false);

        var decision = ClassifyPlaybackPath(sourceUrl, metaData);
        _canSaveAudio = !decision.UseRelay;
        Log?.Invoke($"Playback path decision: {decision.Reason}");

        if (!decision.UseRelay)
        {
            _currentPlaybackUrl = sourceUrl;
            Log?.Invoke("Using direct playback path");
            return;
        }

        try
        {
            _relaySession = new FfmpegRelaySession(sourceUrl, message => Log?.Invoke(message));
            _currentPlaybackUrl = _relaySession.LocalUrl;
            Log?.Invoke($"Using local FFmpeg relay: {_currentPlaybackUrl}");
        }
        catch (Exception ex)
        {
            _relaySession = null;
            _currentPlaybackUrl = sourceUrl;
            Log?.Invoke($"FFmpeg relay unavailable, falling back to source URL: {ex.Message}");
        }
    }

    private static PlaybackPathDecision ClassifyPlaybackPath(string sourceUrl, string? metaData)
    {
        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
            return new PlaybackPathDecision(true, "relay selected because source URL is not absolute");

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return new PlaybackPathDecision(true, "relay selected for .m3u8 source");

        if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mov", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".avi", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
            return new PlaybackPathDecision(false, "direct playback selected for file-extension VOD source");

        if (!string.IsNullOrWhiteSpace(metaData))
        {
            if (metaData.Contains("video/mp4", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("video/x-matroska", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("video/webm", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("video/quicktime", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("video/x-msvideo", StringComparison.OrdinalIgnoreCase))
                return new PlaybackPathDecision(false, "direct playback selected for VOD video metadata");

            if (metaData.Contains("application/vnd.apple.mpegurl", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("application/x-mpegurl", StringComparison.OrdinalIgnoreCase) ||
                metaData.Contains("application/vnd.apple.mpegURL", StringComparison.OrdinalIgnoreCase))
                return new PlaybackPathDecision(true, "relay selected for HLS metadata");
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? new PlaybackPathDecision(false, "direct playback selected for unclassified HTTP source")
            : new PlaybackPathDecision(true, "relay selected for unclassified non-HTTP source");
    }

    private void StopRelay()
    {
        try
        {
            _relaySession?.Dispose();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"FFmpeg relay stop error: {ex.Message}");
        }
        finally
        {
            _relaySession = null;
            _currentPlaybackUrl = null;
        }
    }

    private void ResetDiagnostics()
    {
        UpdateDiagnostics(PlaybackDiagnosticsSnapshot.Empty, logDeltas: false);
    }

    private void PublishPlaybackState(PlayerPlaybackState state)
    {
        _playbackState = state;
        PlaybackStateChanged?.Invoke(state);
    }

    private void UpdateHasActiveVideo(bool hasActiveVideo)
    {
        var nextValue = hasActiveVideo ? 1 : 0;
        if (Interlocked.Exchange(ref _hasActiveVideo, nextValue) == nextValue)
            return;

        VideoActiveChanged?.Invoke(hasActiveVideo);
    }

    private void ReplayAfterStoppedIfNeeded()
    {
        if (!_replayAfterStop || string.IsNullOrWhiteSpace(_pendingReplayUrl))
            return;

        var url = _pendingReplayUrl;
        var metaData = _pendingReplayMetaData;
        _replayAfterStop = false;
        _pendingReplayUrl = null;
        _pendingReplayMetaData = null;

        _ = Task.Run(() =>
        {
            Log?.Invoke("VLC replay starting after stopped event");
            Play(url, metaData);
        });
    }

    private void PublishProgress(long positionMs, long durationMs, bool isSeekable, bool canPause)
    {
        var snapshot = new PlaybackProgressSnapshot(
            Math.Max(positionMs, 0),
            Math.Max(durationMs, 0),
            isSeekable,
            canPause);

        _lastProgress = snapshot;
        ProgressUpdated?.Invoke(snapshot);

        if (!_hasLoggedSeekability && snapshot.DurationMs > 0)
        {
            _hasLoggedSeekability = true;
            Log?.Invoke(
                $"VLC duration detected: {snapshot.DurationText}, seekable={snapshot.IsSeekable}, canPause={snapshot.CanPause}");
        }
    }

    private void SampleDiagnostics()
    {
        try
        {
            if (Volatile.Read(ref _mediaPlayer) is not { } player)
                return;

            using var media = player.Media;
            if (media is null)
            {
                UpdateDiagnostics(PlaybackDiagnosticsSnapshot.Empty, logDeltas: false);
                return;
            }

            var stats = media.Statistics;
            var snapshot = new PlaybackDiagnosticsSnapshot(
                stats.InputBitrate,
                stats.DemuxBitrate,
                stats.DemuxDiscontinuity,
                stats.DisplayedPictures,
                stats.LostPictures,
                stats.LostAudioBuffers);

            UpdateDiagnostics(snapshot, logDeltas: true);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Diagnostics sampling failed: {ex.Message}");
        }
    }

    private void UpdateDiagnostics(PlaybackDiagnosticsSnapshot snapshot, bool logDeltas)
    {
        lock (_diagnosticsLock)
        {
            if (logDeltas)
            {
                var deltaDiscontinuity = snapshot.DemuxDiscontinuity - _lastDiagnostics.DemuxDiscontinuity;
                var deltaLostPictures = snapshot.LostPictures - _lastDiagnostics.LostPictures;
                var deltaLostAudio = snapshot.LostAudioBuffers - _lastDiagnostics.LostAudioBuffers;

                if (deltaDiscontinuity > 0 || deltaLostPictures > 0 || deltaLostAudio > 0)
                {
                    Log?.Invoke(
                        $"Playback diagnostics delta: demux+{deltaDiscontinuity} lostVideo+{deltaLostPictures} lostAudio+{deltaLostAudio}");
                }
            }

            _lastDiagnostics = snapshot;
        }

        DiagnosticsUpdated?.Invoke(snapshot);
    }
}

internal readonly record struct PlaybackPathDecision(bool UseRelay, string Reason);

public enum PlayerPlaybackState
{
    Idle,
    Opening,
    Buffering,
    Playing,
    Paused,
    Stopped,
    Ended,
    Error
}

public enum PlaybackProfile
{
    StableContinuous
}

public readonly record struct PlaybackDiagnosticsSnapshot(
    float InputBitrate,
    float DemuxBitrate,
    int DemuxDiscontinuity,
    int DisplayedPictures,
    int LostPictures,
    int LostAudioBuffers)
{
    public static PlaybackDiagnosticsSnapshot Empty => new();

    public string ToDisplayString()
    {
        return ToInvariantDisplayString();
    }

    public string ToInvariantDisplayString()
    {
        return
            $"Input bitrate: {InputBitrate:F2} kb/s{Environment.NewLine}" +
            $"Demux bitrate: {DemuxBitrate:F2} kb/s{Environment.NewLine}" +
            $"Demux discontinuity: {DemuxDiscontinuity}{Environment.NewLine}" +
            $"Displayed pictures: {DisplayedPictures}{Environment.NewLine}" +
            $"Lost pictures: {LostPictures}{Environment.NewLine}" +
            $"Lost audio buffers: {LostAudioBuffers}";
    }
}
