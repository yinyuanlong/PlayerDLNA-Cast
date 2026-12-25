using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using PlayerDlna.Dlna.Services;
using PlayerDlna.Playback;

namespace PlayerDlna.Dlna;

public enum DmrServiceState
{
    Stopped,
    Ready,
    WaitingForNetwork
}

public class DmrDevice : IDisposable
{
    private static readonly int[] CandidatePorts = [9199, 10243, 10244, 10245, 12000, 13000];
    // Network change notifications arrive in bursts, so let them settle before touching the sockets.
    private static readonly TimeSpan NetworkRecoveryDebounce = TimeSpan.FromMilliseconds(1500);
    // Probing interval while offline. It backs off when nothing changes and resets on every OS notification.
    private static readonly TimeSpan MinRetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryInterval = TimeSpan.FromSeconds(60);
    // Floor between two rebuilds of a running service so a flapping adapter cannot make it restart endlessly.
    private static readonly TimeSpan MinRestartInterval = TimeSpan.FromSeconds(10);
    // State changes arrive in bursts (SetAVTransportURI, Play, the first progress report). They are
    // coalesced so a controller receives one NOTIFY with the latest state per burst.
    private static readonly TimeSpan StateNotificationDelay = TimeSpan.FromMilliseconds(150);

    private readonly AVTransportService _avTransport = new();
    private readonly RenderingControlService _renderingControl = new();
    private readonly ConnectionManagerService _connectionManager = new();
    private readonly SoapHandler _soapHandler = new();
    private readonly EventManager _eventManager = new();
    private readonly object _lifecycleLock = new();
    private readonly object _notificationLock = new();
    private readonly Queue<Action> _pendingNotifications = new();
    private readonly object _stateNotificationLock = new();
    private readonly HashSet<string> _dirtyServices = new(StringComparer.Ordinal);
    private HttpServer? _httpServer;
    private SsdpPublisher? _ssdpPublisher;
    private CancellationTokenSource? _recoveryCts;
    private DmrServiceState _state = DmrServiceState.Stopped;
    private string? _rebuildReason;
    private string? _preferredIpAddress;
    private string _lastLoggedTransportState = "";
    private bool _stateNotificationFlushRunning;
    private TimeSpan _retryInterval = MinRetryInterval;
    private DateTime _lastStartUtc = DateTime.MinValue;
    private bool _started;
    private bool _disposed;
    private bool _networkSubscribed;

    private readonly string _uuid;
    private readonly string _friendlyName;
    private readonly int _port;
    private readonly DiagnosticsOptions _diagnostics;

    public event Action<string>? Log;
    public event Action<string, string>? UriReceived;
    public event Action<string>? TransportStateChanged;
    public event Action<DmrServiceState>? ServiceStateChanged;
    public event Func<bool>? PlayRequested;
    public event Func<bool>? PauseRequested;
    public event Action? StopRequested;
    public event Func<string, string, bool>? SeekRequested;
    public event Func<int, bool>? VolumeRequested;
    public event Func<bool, bool>? MuteRequested;

    // Maps the player's current state to a UPnP transport state (PLAYING, PAUSED_PLAYBACK, ...).
    // The AVTransport service uses it to re-synchronize when a requested transition is not
    // confirmed by a player event.
    public Func<string?>? TransportStateSource { get; set; }

    public string Uuid => _uuid;
    public string FriendlyName => _friendlyName;
    public string? IpAddress => _httpServer?.IpAddress;
    public int? Port => _httpServer?.Port;
    public DmrServiceState ServiceState => _state;
    public string TransportState => _avTransport.TransportState;

    public DmrDevice(string? friendlyName = null, int port = 9199, DiagnosticsOptions? diagnostics = null)
    {
        _uuid = GenerateUuid();
        _friendlyName = friendlyName ?? $"PlayerDlna ({Environment.MachineName})";
        _port = port;
        _diagnostics = diagnostics ?? new DiagnosticsOptions();

        _eventManager.SetLogger(OnLog);
        _eventManager.RegisterStateProvider("AVTransport", () => _avTransport.GetStateVariables());
        _eventManager.RegisterStateProvider("RenderingControl", () => _renderingControl.GetStateVariables());
        _eventManager.RegisterStateProvider("ConnectionManager", () => _connectionManager.GetStateVariables());

        _soapHandler.RegisterService(_avTransport);
        _soapHandler.RegisterService(_renderingControl);
        _soapHandler.RegisterService(_connectionManager);

        _avTransport.TransportStateSource = () => TransportStateSource?.Invoke();
        _avTransport.UriReceived += (uri, meta) =>
        {
            OnLog($"*** URI RECEIVED: {uri}");
            if (!string.IsNullOrEmpty(meta))
                OnLog($"*** META: {meta[..Math.Min(meta.Length, 200)]}");
            _connectionManager.UpdateCurrentProtocolInfo(ParseProtocolInfo(meta));
            Trace("*** UriReceived dispatch begin");
            UriReceived?.Invoke(uri, meta);
            Trace("*** UriReceived dispatch end");
        };
        _avTransport.StateChanged += () =>
        {
            var state = _avTransport.TransportState;

            // State changes only: a changing position is not logged and not evented.
            if (state != _lastLoggedTransportState)
            {
                _lastLoggedTransportState = state;
                OnLog($"AVTransport state -> {state}");
            }

            TransportStateChanged?.Invoke(state);
            ScheduleStateNotification("AVTransport");
        };
        _avTransport.PlayRequested += () =>
        {
            Trace("*** PlayRequested dispatch begin");
            var accepted = PlayRequested?.Invoke() ?? false;
            Trace("*** PlayRequested dispatch end");
            return accepted;
        };
        _avTransport.PauseRequested += () => PauseRequested?.Invoke() ?? false;
        _avTransport.StopRequested += () => StopRequested?.Invoke();
        _avTransport.SeekRequested += (unit, target) => SeekRequested?.Invoke(unit, target) ?? false;
        _renderingControl.VolumeRequested += volume => VolumeRequested?.Invoke(volume) ?? false;
        _renderingControl.MuteRequested += mute => MuteRequested?.Invoke(mute) ?? false;
        _renderingControl.StateChanged += () => ScheduleStateNotification("RenderingControl");
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _started = true;
            _retryInterval = MinRetryInterval;
            SubscribeNetworkEvents();
            StartOrWaitForNetworkLocked(isRecovery: false);
        }

        FlushPendingNotifications();
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            _started = false;
            CancelPendingRecoveryLocked();
            UnsubscribeNetworkEvents();
            StopRuntimeLocked();
            _state = DmrServiceState.Stopped;
            RaiseOrDefer(() => ServiceStateChanged?.Invoke(DmrServiceState.Stopped));
            OnLog("DMR device stopped");
        }

        FlushPendingNotifications();
    }

    private void StartOrWaitForNetworkLocked(bool isRecovery)
    {
        if (!_started || _disposed)
            return;

        if (!IsNetworkReady(out var ipAddress))
        {
            if (StopRuntimeLocked())
                OnLog("Network is offline, DLNA service stopped");
            else if (_state != DmrServiceState.WaitingForNetwork)
                OnLog("Network unavailable, DLNA service waiting for recovery...");

            SetServiceState(DmrServiceState.WaitingForNetwork);
            ScheduleNextRetryLocked();
            return;
        }

        try
        {
            StopRuntimeLocked();

            var services = new IUpnpService[] { _avTransport, _renderingControl, _connectionManager };
            var server = StartHttpServer(ipAddress, services);
            server.FaultDetected += OnHttpFaultDetected;
            _httpServer = server;

            var publisher = new SsdpPublisher(OnLog);
            try
            {
                publisher.FaultDetected += OnSsdpFaultDetected;
                publisher.Publish(_httpServer.IpAddress, _httpServer.Port, _uuid, _friendlyName);
                _ssdpPublisher = publisher;
            }
            catch
            {
                publisher.Dispose();
                throw;
            }

            _lastStartUtc = DateTime.UtcNow;
            _retryInterval = MinRetryInterval;

            var wasWaiting = _state == DmrServiceState.WaitingForNetwork;
            var endpoint = $"{_httpServer.IpAddress}:{_httpServer.Port}";
            SetServiceState(DmrServiceState.Ready);
            OnLog(!isRecovery
                ? $"DMR device ready: {_friendlyName}"
                : wasWaiting
                    ? $"Network recovered, DLNA service restarted on {endpoint}"
                    : $"{_rebuildReason ?? "Network changed"}, DLNA service restarted on {endpoint}");
            _rebuildReason = null;
            if (!isRecovery)
                OnLog($"UUID: {_uuid}");
        }
        catch (Exception ex)
        {
            StopRuntimeLocked();
            SetServiceState(DmrServiceState.WaitingForNetwork);
            OnLog($"DLNA service start failed, retrying in {_retryInterval.TotalSeconds:0}s: {ex.Message}");
            ScheduleNextRetryLocked();
        }
    }

    private bool StopRuntimeLocked()
    {
        if (_ssdpPublisher is null && _httpServer is null)
            return false;

        if (_ssdpPublisher is not null)
        {
            _ssdpPublisher.FaultDetected -= OnSsdpFaultDetected;
            _ssdpPublisher.Dispose();
            _ssdpPublisher = null;
        }

        if (_httpServer is not null)
        {
            _httpServer.FaultDetected -= OnHttpFaultDetected;
            _httpServer.Dispose();
            _httpServer = null;
        }

        return true;
    }

    private void OnHttpFaultDetected(string reason)
    {
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            _retryInterval = MinRetryInterval;
            _rebuildReason = "HTTP listener fault";
            OnLog($"HTTP listener fault detected ({reason}), restarting DLNA service...");
            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }

        FlushPendingNotifications();
    }

    private void SubscribeNetworkEvents()
    {
        if (_networkSubscribed)
            return;

        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        _networkSubscribed = true;
    }

    private void UnsubscribeNetworkEvents()
    {
        if (!_networkSubscribed)
            return;

        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _networkSubscribed = false;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            _retryInterval = MinRetryInterval;

            if (!e.IsAvailable)
            {
                if (StopRuntimeLocked())
                    OnLog("Network connection lost, DLNA service stopped");

                SetServiceState(DmrServiceState.WaitingForNetwork);
                ScheduleNextRetryLocked();
            }
            else
            {
                if (_state == DmrServiceState.WaitingForNetwork)
                    OnLog("Network connection restored, restarting DLNA service...");

                _rebuildReason = null;
                ScheduleRecoveryLocked(NetworkRecoveryDebounce);
            }
        }

        FlushPendingNotifications();
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        // Rebuild unconditionally: after sleep/wake or a Wi-Fi reconnect the address is often the same
        // while the sockets bound to the old link are dead.
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            _retryInterval = MinRetryInterval;
            _rebuildReason = "Network address changed";
            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }

        FlushPendingNotifications();
    }

    private void OnSsdpFaultDetected(string reason)
    {
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            _retryInterval = MinRetryInterval;
            _rebuildReason = "SSDP network fault";
            OnLog($"SSDP network fault detected ({reason}), restarting DLNA service...");
            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }

        FlushPendingNotifications();
    }

    private void ScheduleNextRetryLocked()
    {
        ScheduleRecoveryLocked(_retryInterval);

        var next = _retryInterval + _retryInterval;
        _retryInterval = next > MaxRetryInterval ? MaxRetryInterval : next;
    }

    private void ScheduleRecoveryLocked(TimeSpan delay)
    {
        CancelPendingRecoveryLocked();

        var cts = new CancellationTokenSource();
        _recoveryCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_lifecycleLock)
            {
                if (!_started || _disposed || token.IsCancellationRequested)
                    return;

                var sinceLastStart = DateTime.UtcNow - _lastStartUtc;
                if (_state == DmrServiceState.Ready && sinceLastStart < MinRestartInterval)
                {
                    ScheduleRecoveryLocked(MinRestartInterval - sinceLastStart);
                    return;
                }

                StartOrWaitForNetworkLocked(isRecovery: true);
            }

            FlushPendingNotifications();
        });
    }

    private void CancelPendingRecoveryLocked()
    {
        if (_recoveryCts is null)
            return;

        try { _recoveryCts.Cancel(); } catch { }
        try { _recoveryCts.Dispose(); } catch { }
        _recoveryCts = null;
    }

    private void SetServiceState(DmrServiceState state)
    {
        if (_state == state)
            return;

        _state = state;
        RaiseOrDefer(() => ServiceStateChanged?.Invoke(state));
    }

    // Subscribers may block on the UI thread, so Log/ServiceStateChanged are never raised while the
    // lifecycle lock is held: they are queued here and flushed once the lock has been released.
    private void RaiseOrDefer(Action notification)
    {
        if (!Monitor.IsEntered(_lifecycleLock))
        {
            notification();
            return;
        }

        _pendingNotifications.Enqueue(notification);
    }

    private void FlushPendingNotifications()
    {
        // Held for the whole drain so notifications raised by concurrent threads keep their queue order.
        lock (_notificationLock)
        {
            while (true)
            {
                Action notification;
                lock (_lifecycleLock)
                {
                    if (_pendingNotifications.Count == 0)
                        return;

                    notification = _pendingNotifications.Dequeue();
                }

                notification();
            }
        }
    }

    private static bool IsNetworkReadyInternal(string? preferredIpAddress, out string ipAddress)
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            ipAddress = "127.0.0.1";
            return false;
        }

        // A user-picked adapter wins while it still exists and is up (VPN adapters come and go).
        if (!string.IsNullOrWhiteSpace(preferredIpAddress) && NetworkAdapters.HasIpv4Address(preferredIpAddress))
        {
            ipAddress = preferredIpAddress;
            return true;
        }

        ipAddress = HttpServer.GetBestLocalIpAddress();
        return !string.IsNullOrWhiteSpace(ipAddress) &&
               !string.Equals(ipAddress, "127.0.0.1", StringComparison.Ordinal);
    }

    private bool IsNetworkReady(out string ipAddress) => IsNetworkReadyInternal(_preferredIpAddress, out ipAddress);

    // Switches the binding adapter at runtime; the recovery loop rebuilds the service on it.
    public void SetPreferredIpAddress(string? ipAddress)
    {
        lock (_lifecycleLock)
        {
            if (_preferredIpAddress == ipAddress)
                return;

            _preferredIpAddress = ipAddress;
            _rebuildReason = "Adapter changed";
            OnLog(ipAddress is null
                ? "Adapter selection set to automatic"
                : $"Adapter selection set to {ipAddress}");
            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }

        FlushPendingNotifications();
    }

    public void UpdatePlaybackProgress(PlaybackProgressSnapshot snapshot)
    {
        _avTransport.UpdatePlaybackProgress(snapshot.PositionMs, snapshot.DurationMs, snapshot.IsSeekable);
    }

    // Feeds the player's real state into the transport service. The service mirrors it and tells
    // subscribed controllers; command handlers never set the transport state themselves.
    public void UpdateTransportState(string transportState, string status = "OK")
    {
        _avTransport.UpdateTransportState(transportState, status);
    }

    public void UpdateVolume(int volume)
    {
        _renderingControl.UpdateVolume(volume);
    }

    public void UpdateMute(bool mute)
    {
        _renderingControl.UpdateMute(mute);
    }

    private string BuildDeviceDescription(string ip, int port)
    {
        var ns = XNamespace.Get("urn:schemas-upnp-org:device-1-0");

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "root",
                new XAttribute(XNamespace.Xmlns + "dlna", "urn:schemas-dlna-org:device-1-0"),
                new XElement(ns + "specVersion",
                    new XElement(ns + "major", "1"),
                    new XElement(ns + "minor", "0")),
                new XElement(ns + "URLBase", $"http://{ip}:{port}/"),
                new XElement(ns + "device",
                    new XElement(ns + "deviceType", "urn:schemas-upnp-org:device:MediaRenderer:1"),
                    new XElement(ns + "friendlyName", _friendlyName),
                    new XElement(ns + "manufacturer", "PlayerDlna"),
                    new XElement(ns + "manufacturerURL", "https://github.com/playerdlna"),
                    new XElement(ns + "modelDescription", "PlayerDlna Digital Media Renderer"),
                    new XElement(ns + "modelName", "PlayerDlna DMR"),
                    new XElement(ns + "modelNumber", "1.0"),
                    new XElement(ns + "modelURL", "https://github.com/playerdlna"),
                    new XElement(ns + "serialNumber", Environment.MachineName),
                    new XElement(ns + "UDN", $"uuid:{_uuid}"),
                    new XElement(ns + "UPC", "000000000001"),
                    new XElement(XNamespace.Get("urn:schemas-dlna-org:device-1-0") + "X_DLNACAP", ""),
                    new XElement(XNamespace.Get("urn:schemas-dlna-org:device-1-0") + "X_DLNADOC", "DMR-1.50"),
                    new XElement(ns + "serviceList",
                        BuildServiceElement(_avTransport),
                        BuildServiceElement(_renderingControl),
                        BuildServiceElement(_connectionManager)),
                    new XElement(ns + "presentationURL", $"http://{ip}:{port}/"))));

        return doc.Declaration + Environment.NewLine + doc.ToString();
    }

    private HttpServer StartHttpServer(string ipAddress, IEnumerable<IUpnpService> services)
    {
        var ports = CandidatePorts.Prepend(_port).Distinct();
        Exception? lastException = null;

        foreach (var port in ports)
        {
            try
            {
                var description = BuildDeviceDescription(ipAddress, port);
                var server = new HttpServer(
                    ipAddress,
                    port,
                    _soapHandler,
                    _eventManager,
                    services,
                    description,
                    OnLog,
                    _diagnostics.EnableHttpTrace);
                server.Start();
                if (port != _port)
                    OnLog($"Port {_port} unavailable, switched to {port}");
                return server;
            }
            catch (Exception ex)
            {
                lastException = ex;
                OnLog($"Port {port} unavailable: {ex.Message}");
            }
        }

        throw lastException ?? new InvalidOperationException("Failed to start HTTP server.");
    }

    private static XElement BuildServiceElement(IUpnpService service)
    {
        var ns = XNamespace.Get("urn:schemas-upnp-org:device-1-0");
        return new XElement(ns + "service",
            new XElement(ns + "serviceType", service.ServiceType),
            new XElement(ns + "serviceId", service.ServiceId),
            new XElement(ns + "controlURL", service.ControlUrl),
            new XElement(ns + "eventSubURL", service.EventSubUrl),
            new XElement(ns + "SCPDURL", service.ScpdUrl));
    }

    // Queues a NOTIFY for a service. Changes within StateNotificationDelay are merged into one
    // message carrying the latest state, and independent services are still notified in order.
    private void ScheduleStateNotification(string serviceId)
    {
        lock (_stateNotificationLock)
        {
            _dirtyServices.Add(serviceId);
            if (_stateNotificationFlushRunning)
                return;

            _stateNotificationFlushRunning = true;
        }

        _ = Task.Run(FlushStateNotificationsAsync);
    }

    private async Task FlushStateNotificationsAsync()
    {
        try
        {
            await Task.Delay(StateNotificationDelay).ConfigureAwait(false);

            while (true)
            {
                string[] batch;
                lock (_stateNotificationLock)
                {
                    if (_dirtyServices.Count == 0)
                        return;

                    batch = [.. _dirtyServices];
                    _dirtyServices.Clear();
                }

                foreach (var serviceId in batch)
                {
                    try
                    {
                        IUpnpService service = serviceId switch
                        {
                            "AVTransport" => _avTransport,
                            "RenderingControl" => _renderingControl,
                            _ => _connectionManager
                        };

                        await _eventManager.NotifySubscribersAsync(serviceId, service.GetStateVariables()).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        OnLog($"NotifyStateChange error ({serviceId}): {ex.Message}");
                    }
                }
            }
        }
        finally
        {
            // Anything queued after the last batch was taken is flushed by a new pass.
            bool restart;
            lock (_stateNotificationLock)
            {
                _stateNotificationFlushRunning = false;
                restart = _dirtyServices.Count > 0;
                if (restart)
                    _stateNotificationFlushRunning = true;
            }

            if (restart)
                _ = Task.Run(FlushStateNotificationsAsync);
        }
    }

    private static string GenerateUuid()
    {
        var seed = "PlayerDlna-" + Environment.MachineName;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Guid(hash.AsSpan(0, 16)).ToString();
    }

    private static string ParseProtocolInfo(string metaData)
    {
        if (string.IsNullOrWhiteSpace(metaData))
            return "http-get:*:*:*";

        try
        {
            var doc = XDocument.Parse(metaData);
            var res = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "res");
            var protocolInfo = res?.Attribute("protocolInfo")?.Value;
            return string.IsNullOrWhiteSpace(protocolInfo) ? "http-get:*:*:*" : protocolInfo;
        }
        catch
        {
            return "http-get:*:*:*";
        }
    }

    private void OnLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        RaiseOrDefer(() => Log?.Invoke(line));
    }

    private void Trace(string message)
    {
        if (_diagnostics.EnableHttpTrace)
            OnLog(message);
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            _started = false;
            CancelPendingRecoveryLocked();
            UnsubscribeNetworkEvents();
            StopRuntimeLocked();
            _pendingNotifications.Clear();
        }

        _eventManager.Dispose();
    }
}
