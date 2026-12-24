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
    private static readonly TimeSpan NetworkRecoveryDebounce = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan NetworkRetryInterval = TimeSpan.FromSeconds(5);

    private readonly AVTransportService _avTransport = new();
    private readonly RenderingControlService _renderingControl = new();
    private readonly ConnectionManagerService _connectionManager = new();
    private readonly SoapHandler _soapHandler = new();
    private readonly EventManager _eventManager = new();
    private readonly object _lifecycleLock = new();
    private HttpServer? _httpServer;
    private SsdpPublisher? _ssdpPublisher;
    private CancellationTokenSource? _recoveryCts;
    private bool _started;
    private bool _disposed;
    private bool _networkSubscribed;
    private bool _needsRecovery;

    private readonly string _uuid;
    private readonly string _friendlyName;
    private readonly int _port;
    private readonly DiagnosticsOptions _diagnostics;

    public event Action<string>? Log;
    public event Action<string, string>? UriReceived;
    public event Action<string>? TransportStateChanged;
    public event Action<DmrServiceState>? ServiceStateChanged;
    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? StopRequested;
    public event Func<string, string, bool>? SeekRequested;
    public event Func<int, bool>? VolumeRequested;
    public event Func<bool, bool>? MuteRequested;

    public string Uuid => _uuid;
    public string FriendlyName => _friendlyName;
    public string? IpAddress => _httpServer?.IpAddress;
    public int? Port => _httpServer?.Port;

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
            var state = _avTransport.GetStateVariables()["TransportState"];
            OnLog($"AVTransport state -> {state}");
            TransportStateChanged?.Invoke(state);
            NotifyStateChangeAsync("AVTransport");
        };
        _avTransport.PlayRequested += () =>
        {
            Trace("*** PlayRequested dispatch begin");
            PlayRequested?.Invoke();
            Trace("*** PlayRequested dispatch end");
            return true;
        };
        _avTransport.PauseRequested += () =>
        {
            PauseRequested?.Invoke();
            return true;
        };
        _avTransport.StopRequested += () =>
        {
            StopRequested?.Invoke();
            return true;
        };
        _avTransport.SeekRequested += (unit, target) => SeekRequested?.Invoke(unit, target) ?? false;
        _renderingControl.VolumeRequested += volume => VolumeRequested?.Invoke(volume) ?? false;
        _renderingControl.MuteRequested += mute => MuteRequested?.Invoke(mute) ?? false;
        _renderingControl.StateChanged += () => NotifyStateChangeAsync("RenderingControl");
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _started = true;
            SubscribeNetworkEvents();
            StartOrWaitForNetworkLocked(isRecovery: false);
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            _started = false;
            _needsRecovery = false;
            CancelPendingRecoveryLocked();
            UnsubscribeNetworkEvents();
            StopRuntimeLocked();
        }

        ServiceStateChanged?.Invoke(DmrServiceState.Stopped);
        OnLog("DMR device stopped");
    }

    private void StartOrWaitForNetworkLocked(bool isRecovery)
    {
        if (!_started || _disposed)
            return;

        if (!IsNetworkReady(out var ipAddress))
        {
            StopRuntimeLocked();
            _needsRecovery = true;
            ServiceStateChanged?.Invoke(DmrServiceState.WaitingForNetwork);
            OnLog("Network unavailable, DLNA service waiting for recovery...");
            ScheduleRecoveryLocked(NetworkRetryInterval);
            return;
        }

        try
        {
            StopRuntimeLocked();

            var services = new IUpnpService[] { _avTransport, _renderingControl, _connectionManager };
            _httpServer = StartHttpServer(ipAddress, services);

            var publisher = new SsdpPublisher(OnLog);
            publisher.FaultDetected += OnSsdpFaultDetected;
            publisher.Publish(_httpServer.IpAddress, _httpServer.Port, _uuid, _friendlyName);
            _ssdpPublisher = publisher;

            _needsRecovery = false;
            ServiceStateChanged?.Invoke(DmrServiceState.Ready);
            OnLog(isRecovery
                ? $"Network recovered, DLNA service restarted on {ipAddress}:{_httpServer.Port}"
                : $"DMR device ready: {_friendlyName}");
            if (!isRecovery)
                OnLog($"UUID: {_uuid}");
        }
        catch (Exception ex)
        {
            StopRuntimeLocked();
            _needsRecovery = true;
            ServiceStateChanged?.Invoke(DmrServiceState.WaitingForNetwork);
            OnLog($"DLNA start deferred due to network error: {ex.Message}");
            ScheduleRecoveryLocked(NetworkRetryInterval);
        }
    }

    private void StopRuntimeLocked()
    {
        if (_ssdpPublisher is not null)
        {
            _ssdpPublisher.FaultDetected -= OnSsdpFaultDetected;
            _ssdpPublisher.Dispose();
            _ssdpPublisher = null;
        }

        _httpServer?.Dispose();
        _httpServer = null;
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

            _needsRecovery = true;
            if (!e.IsAvailable)
            {
                StopRuntimeLocked();
                ServiceStateChanged?.Invoke(DmrServiceState.WaitingForNetwork);
                OnLog("Network connection lost, waiting for recovery...");
                ScheduleRecoveryLocked(NetworkRetryInterval);
            }
            else
            {
                OnLog("Network connection restored, scheduling DLNA restart...");
                ScheduleRecoveryLocked(NetworkRecoveryDebounce);
            }
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            if (!IsNetworkReady(out var currentIp) ||
                !string.Equals(currentIp, _httpServer?.IpAddress, StringComparison.OrdinalIgnoreCase))
            {
                _needsRecovery = true;
            }

            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }
    }

    private void OnSsdpFaultDetected(string reason)
    {
        lock (_lifecycleLock)
        {
            if (!_started || _disposed)
                return;

            _needsRecovery = true;
            OnLog($"SSDP network fault detected ({reason}), scheduling DLNA restart...");
            ScheduleRecoveryLocked(NetworkRecoveryDebounce);
        }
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
                await Task.Delay(delay, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_lifecycleLock)
            {
                if (!_started || _disposed || token.IsCancellationRequested)
                    return;

                var hasNetwork = IsNetworkReady(out var currentIp);
                var ipChanged = hasNetwork &&
                                !string.Equals(currentIp, _httpServer?.IpAddress, StringComparison.OrdinalIgnoreCase);

                if (!hasNetwork || _needsRecovery || _httpServer is null || _ssdpPublisher is null || ipChanged)
                    StartOrWaitForNetworkLocked(isRecovery: true);
            }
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

    private static bool IsNetworkReady(out string ipAddress)
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            ipAddress = "127.0.0.1";
            return false;
        }

        ipAddress = HttpServer.GetBestLocalIpAddress();
        return !string.IsNullOrWhiteSpace(ipAddress) &&
               !string.Equals(ipAddress, "127.0.0.1", StringComparison.Ordinal);
    }

    public void UpdatePlaybackProgress(PlaybackProgressSnapshot snapshot)
    {
        _avTransport.UpdatePlaybackProgress(snapshot.PositionMs, snapshot.DurationMs, snapshot.IsSeekable);
    }

    public void UpdateTransportState(string transportState)
    {
        _avTransport.UpdateTransportState(transportState);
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

    private async void NotifyStateChangeAsync(string serviceId)
    {
        try
        {
            IUpnpService service = serviceId switch
            {
                "AVTransport" => _avTransport,
                "RenderingControl" => _renderingControl,
                _ => _connectionManager
            };

            await _eventManager.NotifySubscribersAsync(serviceId, service.GetStateVariables());
        }
        catch (Exception ex)
        {
            OnLog($"NotifyStateChange error: {ex.Message}");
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
        Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");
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
            _needsRecovery = false;
            CancelPendingRecoveryLocked();
            UnsubscribeNetworkEvents();
            StopRuntimeLocked();
        }

        _eventManager.Dispose();
    }
}
