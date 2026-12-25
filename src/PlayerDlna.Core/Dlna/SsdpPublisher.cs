using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PlayerDlna.Dlna;

public class SsdpPublisher : IDisposable
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.255.250");
    private const int SsdpPort = 1900;

    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;
    private UdpClient? _listener;
    private UdpClient? _announcer;
    private string _location = "";
    private string _uuid = "";
    private string _friendlyName = "";
    private int _faultSignaled;

    public event Action<string>? FaultDetected;

    public SsdpPublisher(Action<string> log)
    {
        _log = log;
    }

    public void Publish(string ip, int port, string uuid, string friendlyName)
    {
        _location = $"http://{ip}:{port}/description.xml";
        _uuid = uuid;
        _friendlyName = friendlyName;

        _cts = new CancellationTokenSource();
        _listener = CreateListener(ip);
        _announcer = CreateAnnouncer(ip);

        _ = Task.Run(() => ListenAsync(_cts.Token));
        _ = Task.Run(() => AnnouncementLoopAsync(_cts.Token));
        _ = Task.Run(SendAliveSafelyAsync);

        _log($"SSDP publisher started - {friendlyName} [{uuid}]");
    }

    private async Task SendAliveSafelyAsync()
    {
        try
        {
            await SendAliveAsync();
        }
        catch (Exception ex)
        {
            _log($"SSDP initial alive error: {ex.Message}");
            SignalFault(ex.Message);
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        if (_listener == null)
            return;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _listener.ReceiveAsync(cancellationToken);
                var request = Encoding.ASCII.GetString(result.Buffer);
                if (IsDiscoveryRequest(request))
                {
                    _log($"SSDP M-SEARCH from {result.RemoteEndPoint}");
                    await RespondToSearchAsync(result.RemoteEndPoint, request, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                _log($"SSDP listen socket error: {ex.Message}");
                SignalFault(ex.Message);
                break;
            }
            catch (Exception ex)
            {
                _log($"SSDP listen error: {ex.Message}");
                SignalFault(ex.Message);
                break;
            }
        }
    }

    private async Task AnnouncementLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                try
                {
                    await SendAliveAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log($"SSDP announcement error: {ex.Message}");
                    SignalFault(ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RespondToSearchAsync(IPEndPoint remoteEndPoint, string request, CancellationToken cancellationToken)
    {
        if (_announcer == null)
            return;

        var st = GetHeaderValue(request, "ST");
        if (string.IsNullOrWhiteSpace(st))
            return;

        foreach (var target in GetSearchTargets())
        {
            if (!MatchesSearchTarget(st, target.SearchTarget))
                continue;

            var response = BuildSearchResponse(target.SearchTarget, target.Usn);
            var bytes = Encoding.ASCII.GetBytes(response);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _announcer.SendAsync(bytes, bytes.Length, remoteEndPoint);
            }
            catch (SocketException ex)
            {
                _log($"SSDP search response error: {ex.Message}");
                SignalFault(ex.Message);
                break;
            }
        }
    }

    private async Task SendAliveAsync()
    {
        if (_announcer == null)
            return;

        foreach (var target in GetSearchTargets())
        {
            var notify = BuildNotify("ssdp:alive", target.SearchTarget, target.Usn);
            var bytes = Encoding.ASCII.GetBytes(notify);
            await _announcer.SendAsync(bytes, bytes.Length, new IPEndPoint(MulticastAddress, SsdpPort));
        }
    }

    private async Task SendByeByeAsync()
    {
        if (_announcer == null)
            return;

        foreach (var target in GetSearchTargets())
        {
            try
            {
                var notify = BuildNotify("ssdp:byebye", target.SearchTarget, target.Usn);
                var bytes = Encoding.ASCII.GetBytes(notify);
                await _announcer.SendAsync(bytes, bytes.Length, new IPEndPoint(MulticastAddress, SsdpPort));
            }
            catch
            {
                break;
            }
        }
    }

    private void SignalFault(string reason)
    {
        if (Interlocked.Exchange(ref _faultSignaled, 1) == 0)
            FaultDetected?.Invoke(reason);
    }

    private IEnumerable<(string SearchTarget, string Usn)> GetSearchTargets()
    {
        yield return ("upnp:rootdevice", $"uuid:{_uuid}::upnp:rootdevice");
        yield return ($"uuid:{_uuid}", $"uuid:{_uuid}");
        yield return ("urn:schemas-upnp-org:device:MediaRenderer:1", $"uuid:{_uuid}::urn:schemas-upnp-org:device:MediaRenderer:1");
        yield return ("urn:schemas-upnp-org:service:AVTransport:1", $"uuid:{_uuid}::urn:schemas-upnp-org:service:AVTransport:1");
        yield return ("urn:schemas-upnp-org:service:RenderingControl:1", $"uuid:{_uuid}::urn:schemas-upnp-org:service:RenderingControl:1");
        yield return ("urn:schemas-upnp-org:service:ConnectionManager:1", $"uuid:{_uuid}::urn:schemas-upnp-org:service:ConnectionManager:1");
    }

    private string BuildSearchResponse(string st, string usn)
    {
        return string.Join("\r\n", new[]
        {
            "HTTP/1.1 200 OK",
            "CACHE-CONTROL: max-age=1800",
            $"DATE: {DateTime.UtcNow:R}",
            "EXT:",
            $"LOCATION: {_location}",
            "SERVER: Windows/10.0 UPnP/1.0 PlayerDlna/1.0",
            $"ST: {st}",
            $"USN: {usn}",
            "",
            ""
        });
    }

    private string BuildNotify(string nts, string nt, string usn)
    {
        return string.Join("\r\n", new[]
        {
            "NOTIFY * HTTP/1.1",
            $"HOST: {MulticastAddress}:{SsdpPort}",
            "CACHE-CONTROL: max-age=1800",
            $"LOCATION: {_location}",
            $"NT: {nt}",
            $"NTS: {nts}",
            "SERVER: Windows/10.0 UPnP/1.0 PlayerDlna/1.0",
            $"USN: {usn}",
            "",
            ""
        });
    }

    private static bool IsDiscoveryRequest(string request)
    {
        return request.StartsWith("M-SEARCH * HTTP/1.1", StringComparison.OrdinalIgnoreCase) &&
               request.Contains("MAN: \"ssdp:discover\"", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesSearchTarget(string requestedSt, string candidateSt)
    {
        return requestedSt.Equals("ssdp:all", StringComparison.OrdinalIgnoreCase) ||
               requestedSt.Equals(candidateSt, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetHeaderValue(string request, string headerName)
    {
        var lines = request.Split(["\r\n"], StringSplitOptions.None);
        foreach (var line in lines)
        {
            if (line.StartsWith(headerName + ":", StringComparison.OrdinalIgnoreCase))
                return line[(headerName.Length + 1)..].Trim();
        }

        return "";
    }

    private static UdpClient CreateListener(string ip)
    {
        var client = new UdpClient(AddressFamily.InterNetwork);
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        client.ExclusiveAddressUse = false;
        // Bind to the concrete address, not the wildcard: Windows' own SSDP Discovery service also
        // holds UDP 1900, and with two wildcard bindings unicast M-SEARCH packets can be delivered
        // to that service instead of this one. A specific binding wins the unicast delivery.
        client.Client.Bind(new IPEndPoint(IPAddress.Parse(ip), SsdpPort));
        client.JoinMulticastGroup(MulticastAddress, IPAddress.Parse(ip));
        return client;
    }

    private static UdpClient CreateAnnouncer(string ip)
    {
        var client = new UdpClient(new IPEndPoint(IPAddress.Parse(ip), 0));
        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
        client.EnableBroadcast = true;
        return client;
    }

    public void Dispose()
    {
        try
        {
            SendByeByeAsync().Wait(TimeSpan.FromMilliseconds(300));
        }
        catch
        {
        }

        if (_cts != null)
        {
            try { _cts.Cancel(); } catch { }
            try { _cts.Dispose(); } catch { }
            _cts = null;
        }

        try { _listener?.Dispose(); } catch { }
        try { _announcer?.Dispose(); } catch { }
        _listener = null;
        _announcer = null;
    }
}
