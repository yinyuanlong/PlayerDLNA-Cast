using LibVLCSharp.Shared;

namespace PlayerDlna.Playback;

public sealed class VlcPlayerHost : IDisposable
{
    // After a seek VLC keeps announcing the old position until the seek is performed. Progress
    // reports that far from the target are dropped for this long, or until the player gets close.
    private static readonly TimeSpan SeekSettleWindow = TimeSpan.FromSeconds(5);
    private const long SeekSettleToleranceMs = 3000;

    private readonly object _initLock = new();
    private readonly object _stateLock = new();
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
    // The welcome overlay must stay up until the first frame is really on screen: collapsing it at
    // the Playing/Vout events still leaves a white gap (the video HWND is unpainted until then).
    private volatile bool _videoPendingFirstFrame;
    private System.Threading.Timer? _firstFrameFallback;
    private bool _pauseWhenPlaying;
    private int _lastBufferingStep = -1;
    private long? _pendingSeekTargetMs;
    private DateTime _seekSettleDeadlineUtc;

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
    // Single source of truth for "what is playing right now"; the UPnP transport state and the UI
    // both derive from it.
    public PlayerPlaybackState State => _playbackState;

    public VlcPlayerHost(int initialVolume = 80)
    {
        _volume = Math.Clamp(initialVolume, 0, 100);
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

        mediaPlayer.Vout += (_, e) =>
        {
            if (e.Count > 0)
                MarkVideoPending();
            else
                MarkVideoInactive();
        };
        mediaPlayer.EncounteredError += (_, _) =>
        {
            Log?.Invoke("VLC playback error");
            MarkVideoInactive();
            PublishPlaybackState(PlayerPlaybackState.Error);
            ResetDiagnostics();
        };
        mediaPlayer.Opening += (_, _) =>
        {
            Log?.Invoke("VLC opening stream");
            MarkVideoInactive();
            PublishPlaybackState(PlayerPlaybackState.Opening);
            ResetDiagnostics();
        };
        mediaPlayer.Buffering += (_, e) =>
        {
            // One log line per 20 % instead of one per percent.
            var step = (int)Math.Clamp(e.Cache, 0, 100) / 20;
            if (step == _lastBufferingStep)
                return;

            _lastBufferingStep = step;
            Log?.Invoke($"VLC buffering {e.Cache:F0}%");

            // VLC also reports buffering while an item is already playing (right after the start
            // and around seeks). The transport state stays PLAYING then: UPnP has no "buffering"
            // state, and controllers would otherwise sit on TRANSITIONING long after the video runs.
            if (_playbackState is not (PlayerPlaybackState.Playing or PlayerPlaybackState.Paused))
                PublishPlaybackState(PlayerPlaybackState.Buffering);
        };
        mediaPlayer.TimeChanged += (_, e) =>
        {
            // VLC reports 0 once more while tearing the input down; that would pull the controller's
            // progress bar back to the start right after the media ended or was stopped.
            if (_playbackState is PlayerPlaybackState.Ended or PlayerPlaybackState.Stopped or PlayerPlaybackState.Idle)
                return;

            // The clock only ticks once frames are flowing, so this is the "first frame is on
            // screen" signal that retires the welcome overlay.
            if (_videoPendingFirstFrame)
                ConfirmVideoActive();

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
                MarkVideoPending();

            Log?.Invoke("VLC playback started");
            PublishPlaybackState(PlayerPlaybackState.Playing);
            PublishProgress(mediaPlayer.Time, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
            StartDiagnostics();

            if (_pauseWhenPlaying)
            {
                _pauseWhenPlaying = false;
                try
                {
                    mediaPlayer.SetPause(true);
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"VLC deferred pause failed: {ex.Message}");
                }
            }
        };
        mediaPlayer.Paused += (_, _) =>
        {
            Log?.Invoke("VLC paused");
            PublishPlaybackState(PlayerPlaybackState.Paused);
            PublishProgress(mediaPlayer.Time, mediaPlayer.Length, mediaPlayer.IsSeekable, mediaPlayer.CanPause);
        };
        mediaPlayer.Stopped += (_, _) =>
        {
            MarkVideoInactive();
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
            MarkVideoInactive();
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
        _pauseWhenPlaying = false;
        _lastBufferingStep = -1;
        _pendingSeekTargetMs = null;
        ResetDiagnostics();
        SelectPlaybackPath(url, metaData);

        var playbackUrl = _currentPlaybackUrl ?? url;
        Media media;
        try
        {
            var player = EnsureInitialized();
            media = new Media(_libVlc!, new Uri(playbackUrl));
        }
        catch (Exception ex)
        {
            Log?.Invoke($"VLC failed to open '{playbackUrl}': {ex.Message}");
            PublishPlaybackState(PlayerPlaybackState.Error);
            return;
        }

        using (media)
        {
            foreach (var option in GetProfileOptions(_playbackProfile))
                media.AddOption(option);

            Log?.Invoke($"VLC source URL: {url}");
            Log?.Invoke($"VLC playback URL: {playbackUrl}");
            Log?.Invoke($"VLC playback profile: {_playbackProfile}");
            MarkVideoInactive();

            // Announce the transition now instead of waiting for VLC's Opening event, so a
            // controller polling right after SetAVTransportURI never sees the previous item.
            PublishPlaybackState(PlayerPlaybackState.Opening);
            try
            {
                Volatile.Read(ref _mediaPlayer)?.Play(media);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"VLC refused to start playback: {ex.Message}");
                PublishPlaybackState(PlayerPlaybackState.Error);
            }
        }
    }

    // The UPnP Play action: resumes a paused item, replays one that ended, or starts the loaded
    // media. An item that is already opening or playing is left alone, so controllers that send
    // SetAVTransportURI followed by Play do not open the media twice.
    public bool Play()
    {
        if (!HasMedia)
            return false;

        switch (_playbackState)
        {
            case PlayerPlaybackState.Opening:
            case PlayerPlaybackState.Buffering:
            case PlayerPlaybackState.Playing:
                _pauseWhenPlaying = false;
                return true;
        }

        if (IsPaused && _playbackState is not (PlayerPlaybackState.Ended or PlayerPlaybackState.Error or PlayerPlaybackState.Stopped))
        {
            Volatile.Read(ref _mediaPlayer)?.SetPause(false);
            return true;
        }

        if (_playbackState == PlayerPlaybackState.Ended && !_stoppedAfterEnd)
        {
            // The stop following the end of the media is still pending: wait for it, then replay.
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
                    TryPlay(_currentUrl!, _currentMetaData);
                }
            }
            catch (Exception ex)
            {
                Log?.Invoke($"VLC stop before replay failed: {ex.Message}");
                _replayAfterStop = false;
                TryPlay(_currentUrl!, _currentMetaData);
            }

            return true;
        }

        if (_playbackState == PlayerPlaybackState.Ended)
            Log?.Invoke("VLC replay starting from prepared stopped state");

        TryPlay(_currentUrl!, _currentMetaData);
        return true;
    }

    private void TryPlay(string url, string? metaData)
    {
        try
        {
            Play(url, metaData);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"VLC failed to start playback: {ex.Message}");
            PublishPlaybackState(PlayerPlaybackState.Error);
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
        var wasEnded = _playbackState == PlayerPlaybackState.Ended;
        Interlocked.Increment(ref _playbackOperationVersion);
        _replayAfterStop = false;
        _pendingReplayUrl = null;
        _pendingReplayMetaData = null;
        _stopAfterEndInProgress = false;
        _stoppedAfterEnd = false;
        _pauseWhenPlaying = false;
        _pendingSeekTargetMs = null;
        MarkVideoInactive();
        Volatile.Read(ref _mediaPlayer)?.Stop();
        StopRelay();

        // VLC raises no Stopped event when nothing was playing, so the stop is reported here as
        // well. The "ended" state is kept because the UI and the replay logic build on it.
        if (!wasEnded && _playbackState != PlayerPlaybackState.Stopped)
            PublishPlaybackState(PlayerPlaybackState.Stopped);
    }

    // Returns false when the current media cannot be paused, so the controller gets an error
    // instead of being told "paused" while the video keeps playing.
    public bool Pause()
    {
        if (_playbackState == PlayerPlaybackState.Paused && IsPaused)
            return true;

        var player = Volatile.Read(ref _mediaPlayer);
        if (player is null)
            return false;

        if (!IsPlaying)
        {
            // The input is still opening or buffering and cannot be paused yet; keep the request
            // until playback has started.
            if (_playbackState is PlayerPlaybackState.Opening or PlayerPlaybackState.Buffering)
            {
                _pauseWhenPlaying = true;
                return true;
            }

            return false;
        }

        if (!player.CanPause)
            return false;

        player.SetPause(true);
        return true;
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

        // Report the target right away: VLC keeps announcing the old position for a moment while
        // the seek is performed, which would make the controller's progress bar jump back and forth.
        _pendingSeekTargetMs = bounded;
        _seekSettleDeadlineUtc = DateTime.UtcNow + SeekSettleWindow;
        PublishProgressCore(bounded, length, player.IsSeekable, player.CanPause);
        Log?.Invoke($"VLC seek requested: {PlaybackProgressSnapshot.FormatMilliseconds(bounded)}");
        return true;
    }

    public void TogglePause()
    {
        if (!HasMedia)
            return;

        if (IsPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }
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
        _firstFrameFallback?.Dispose();
        _firstFrameFallback = null;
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
            PlaybackProfile.FastStart =>
            [
                ":network-caching=1000",
                ":live-caching=1000",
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
        lock (_stateLock)
        {
            _playbackState = state;
        }

        PlaybackStateChanged?.Invoke(state);
    }

    private void UpdateHasActiveVideo(bool hasActiveVideo)
    {
        var nextValue = hasActiveVideo ? 1 : 0;
        if (Interlocked.Exchange(ref _hasActiveVideo, nextValue) == nextValue)
            return;

        VideoActiveChanged?.Invoke(hasActiveVideo);
    }

    // A cast with video has started, but the first frame is not on screen yet: keep the welcome
    // overlay up and start the fallback clock. VLC's Playing and Vout events fire before the
    // first frame is composited, so confirming on them alone leaves a white gap.
    private void MarkVideoPending()
    {
        _videoPendingFirstFrame = true;
        _firstFrameFallback ??= new System.Threading.Timer(OnFirstFrameFallback, null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            // Streams that never reach the first clock tick must not keep the overlay forever.
            _firstFrameFallback.Change(2000, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ConfirmVideoActive()
    {
        _videoPendingFirstFrame = false;
        try
        {
            _firstFrameFallback?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }

        UpdateHasActiveVideo(true);
    }

    private void OnFirstFrameFallback(object? state)
    {
        if (!_videoPendingFirstFrame)
            return;

        Log?.Invoke("No first-frame clock tick within 2s, showing video anyway");
        ConfirmVideoActive();
    }

    private void MarkVideoInactive()
    {
        _videoPendingFirstFrame = false;
        try
        {
            _firstFrameFallback?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }

        UpdateHasActiveVideo(false);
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
            TryPlay(url, metaData);
        });
    }

    private void PublishProgress(long positionMs, long durationMs, bool isSeekable, bool canPause)
    {
        if (_pendingSeekTargetMs is { } seekTarget)
        {
            var settled = Math.Abs(positionMs - seekTarget) <= SeekSettleToleranceMs;
            if (!settled && DateTime.UtcNow < _seekSettleDeadlineUtc)
                return;

            _pendingSeekTargetMs = null;
        }

        PublishProgressCore(positionMs, durationMs, isSeekable, canPause);
    }

    private void PublishProgressCore(long positionMs, long durationMs, bool isSeekable, bool canPause)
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
    StableContinuous,
    FastStart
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
