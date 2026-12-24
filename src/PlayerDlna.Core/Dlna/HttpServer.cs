using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Dlna;

public class HttpServer : IDisposable
{
    private const string ServerHeader = "Microsoft-Windows/10.0 UPnP/1.0 PlayerDlna/1.0";
    // A controller that opens a connection and stops sending must not keep a socket and a task
    // alive forever (phones pre-connect sockets all the time and then go to sleep).
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(15);
    // SOAP bodies carry a few KB of metadata; anything far larger is a bug or an abuse attempt.
    private const int MaxBodyBytes = 1024 * 1024;
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(250);
    private const int AcceptFailureLimit = 20;

    private readonly SoapHandler _soapHandler;
    private readonly EventManager _eventManager;
    private readonly Dictionary<string, IUpnpService> _services;
    private readonly string _deviceDescription;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string> _log;
    private readonly TcpListener _listener;
    private readonly bool _enableTrace;
    private int _faultSignaled;

    // Raised once when the listener stops accepting connections (the network adapter vanished,
    // for example) so the owner can rebuild the service.
    public event Action<string>? FaultDetected;

    public int Port { get; }
    public string IpAddress { get; }

    public HttpServer(string ipAddress, int port, SoapHandler soapHandler, EventManager eventManager,
        IEnumerable<IUpnpService> services, string deviceDescription, Action<string> log, bool enableTrace = false)
    {
        IpAddress = ipAddress;
        Port = port;
        _soapHandler = soapHandler;
        _eventManager = eventManager;
        _services = services.ToDictionary(s => s.ScpdUrl, s => s);
        _deviceDescription = deviceDescription;
        _log = log;
        _enableTrace = enableTrace;
        _listener = new TcpListener(IPAddress.Parse(ipAddress), port);
    }

    public void Start()
    {
        _listener.Start();
        _ = ListenAsync();
        _log($"HTTP server started on http://{IpAddress}:{Port}/");
        _log($"Local IP: {IpAddress}");
    }

    private async Task ListenAsync()
    {
        var consecutiveFailures = 0;

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                consecutiveFailures = 0;
                _ = Task.Run(() => HandleClientAsync(client));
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
                if (_cts.IsCancellationRequested)
                    break;

                // Back off instead of spinning on a broken listener; after a run of failures let the
                // owner rebuild the service.
                consecutiveFailures++;
                _log($"HTTP listen error ({consecutiveFailures}): {ex.Message}");
                if (consecutiveFailures == AcceptFailureLimit)
                    SignalFault($"listener failed {AcceptFailureLimit} times in a row: {ex.Message}");

                try
                {
                    await Task.Delay(AcceptRetryDelay, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void SignalFault(string reason)
    {
        if (Interlocked.Exchange(ref _faultSignaled, 1) == 0)
            FaultDetected?.Invoke(reason);
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;
        var stopwatch = Stopwatch.StartNew();
        var remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "?";
        var method = "";
        var path = "";
        var requestReceived = false;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeoutCts.CancelAfter(ReceiveTimeout);

        try
        {
            using var stream = client.GetStream();

            var (requestLine, headers) = await ReadRequestHeadersAsync(stream, timeoutCts.Token);
            TraceTiming(stopwatch, "request headers read");
            if (string.IsNullOrWhiteSpace(requestLine))
                return;

            requestReceived = true;

            var parts = requestLine.Split(' ');
            if (parts.Length < 2)
                return;

            method = parts[0].ToUpperInvariant();
            path = parts[1];

            _log($">>> {method} {path} from {remoteEp}");
            TraceRequestHeaders(headers);

            if (headers.TryGetValue("Expect", out var expect) &&
                expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                await SendContinueAsync(stream);
                TraceTiming(stopwatch, "100 Continue sent");
            }

            var (body, tooLarge) = await ReadBodyAsync(stream, headers, timeoutCts.Token);
            if (tooLarge)
            {
                _log($"Rejected {method} {path} from {remoteEp}: body larger than {MaxBodyBytes} bytes");
                await SendResponseAsync(stream, 413, "Payload Too Large", "text/plain; charset=\"utf-8\"", "Payload Too Large");
                return;
            }

            TraceTiming(stopwatch, $"request body read ({Encoding.UTF8.GetByteCount(body)} bytes decoded to {body.Length} chars)");

            if (method == "GET" && path == "/description.xml")
            {
                _log("Serving device description");
                await SendResponseAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", _deviceDescription);
                TraceTiming(stopwatch, "description response sent");
            }
            else if (method == "GET" && _services.TryGetValue(path, out var scpdService))
            {
                _log($"Serving SCPD for {scpdService.ServiceId}");
                await SendResponseAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", scpdService.ScpdXml);
                TraceTiming(stopwatch, "SCPD response sent");
            }
            else if (method == "POST" && path.EndsWith("/control", StringComparison.OrdinalIgnoreCase))
            {
                await HandleSoapRequestAsync(stream, path, headers, body, stopwatch);
            }
            else if (method == "SUBSCRIBE")
            {
                await HandleSubscribeAsync(stream, headers, path);
                TraceTiming(stopwatch, "SUBSCRIBE response sent");
            }
            else if (method == "UNSUBSCRIBE")
            {
                await HandleUnsubscribeAsync(stream, headers, path);
                TraceTiming(stopwatch, "UNSUBSCRIBE response sent");
            }
            else
            {
                _log($"Unhandled: {method} {path}");
                await SendResponseAsync(stream, 404, "Not Found", "text/plain; charset=\"utf-8\"", "Not Found");
                TraceTiming(stopwatch, "404 response sent");
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown, or a client that stopped sending halfway through a request.
            if (requestReceived && !_cts.IsCancellationRequested)
                _log($"Request timed out: {method} {path} from {remoteEp}");
        }
        catch (Exception ex)
        {
            _log($"Request error ({method} {path} from {remoteEp}): {ex.Message}");
        }
    }

    private async Task HandleSoapRequestAsync(NetworkStream stream, string path, Dictionary<string, string> headers,
        string body, Stopwatch stopwatch)
    {
        var soapAction = headers.GetValueOrDefault("SOAPACTION") ?? "";
        _log($"SOAP [{path}] Action: {soapAction}");

        if (_enableTrace)
        {
            if (body.Length < 500)
                _log($"SOAP Body: {body}");
            else
                _log($"SOAP Body (first 500): {body[..500]}");
        }

        var (statusCode, responseBody) = _soapHandler.HandleRequest(soapAction, body, path);
        TraceTiming(stopwatch, $"SOAP handled with status {statusCode}");
        _log($"SOAP Response status: {statusCode}");

        if (_enableTrace && responseBody.Length < 500)
            _log($"SOAP Response: {responseBody}");

        await SendResponseAsync(stream, statusCode, statusCode == 200 ? "OK" : "Internal Server Error",
            "text/xml; charset=\"utf-8\"", responseBody, new Dictionary<string, string> { ["EXT"] = "" });
        TraceTiming(stopwatch, "SOAP response sent");
    }

    private void TraceTiming(Stopwatch stopwatch, string message)
    {
        if (_enableTrace)
            _log($"HTTP +{stopwatch.ElapsedMilliseconds}ms {message}");
    }

    private void TraceRequestHeaders(Dictionary<string, string> headers)
    {
        if (!_enableTrace)
            return;

        var contentLength = headers.GetValueOrDefault("Content-Length") ?? "";
        var soapAction = headers.GetValueOrDefault("SOAPACTION") ?? "";
        var expect = headers.GetValueOrDefault("Expect") ?? "";
        var transferEncoding = headers.GetValueOrDefault("Transfer-Encoding") ?? "";
        var connection = headers.GetValueOrDefault("Connection") ?? "";

        _log(
            $"HTTP headers: Content-Length={contentLength}; SOAPACTION={soapAction}; Expect={expect}; Transfer-Encoding={transferEncoding}; Connection={connection}");
    }

    private async Task HandleSubscribeAsync(NetworkStream stream, Dictionary<string, string> headers, string path)
    {
        var serviceId = path.Replace("/event", "").TrimStart('/');
        var callback = headers.GetValueOrDefault("CALLBACK") ?? "";
        var timeoutStr = headers.GetValueOrDefault("TIMEOUT") ?? "Second-1800";
        var sid = headers.GetValueOrDefault("SID") ?? "";
        var timeout = ParseTimeout(timeoutStr);

        _log($"SUBSCRIBE service={serviceId} callback={callback} timeout={timeoutStr} sid={sid}");

        // A renewal carries the SID issued before. Unknown SIDs are rejected (412) so the
        // controller subscribes again instead of waiting for events that never come.
        if (!string.IsNullOrEmpty(sid))
        {
            if (_eventManager.Renew(serviceId, sid, timeout, out var renewedTimeout))
            {
                await SendHeaderOnlyResponseAsync(stream, 200, "OK", new Dictionary<string, string>
                {
                    ["SID"] = sid,
                    ["TIMEOUT"] = $"Second-{renewedTimeout}"
                });
            }
            else
            {
                await SendHeaderOnlyResponseAsync(stream, 412, "Precondition Failed");
            }

            return;
        }

        try
        {
            var (newSid, actualTimeout) = _eventManager.Subscribe(serviceId, callback, timeout);
            _log($"SUBSCRIBE OK: SID={newSid} timeout={actualTimeout}s");

            await SendHeaderOnlyResponseAsync(stream, 200, "OK", new Dictionary<string, string>
            {
                ["SID"] = newSid,
                ["TIMEOUT"] = $"Second-{actualTimeout}"
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    await _eventManager.SendInitialEventAsync(serviceId, newSid);
                }
                catch (Exception ex)
                {
                    _log($"Initial event error: {ex.Message}");
                }
            });
        }
        catch (UpnpException ex)
        {
            _log($"SUBSCRIBE failed: {ex.ErrorCode} {ex.ErrorDescription}");
            await SendHeaderOnlyResponseAsync(stream, ex.ErrorCode, "Precondition Failed");
        }
    }

    private async Task HandleUnsubscribeAsync(NetworkStream stream, Dictionary<string, string> headers, string path)
    {
        var serviceId = path.Replace("/event", "").TrimStart('/');
        var sid = headers.GetValueOrDefault("SID") ?? "";

        _log($"UNSUBSCRIBE service={serviceId} SID={sid}");
        _eventManager.Unsubscribe(serviceId, sid);

        await SendHeaderOnlyResponseAsync(stream, 200, "OK");
    }

    private static async Task<(string RequestLine, Dictionary<string, string> Headers)> ReadRequestHeadersAsync(
        NetworkStream stream, CancellationToken cancellationToken)
    {
        const int maxHeaderBytes = 64 * 1024;
        var bytes = new List<byte>(4096);
        var singleByte = new byte[1];

        while (bytes.Count < maxHeaderBytes)
        {
            var read = await stream.ReadAsync(singleByte.AsMemory(0, 1), cancellationToken);
            if (read == 0)
                break;

            bytes.Add(singleByte[0]);
            if (EndsWithHeaderTerminator(bytes))
                break;
        }

        if (bytes.Count >= maxHeaderBytes)
            throw new InvalidOperationException("HTTP request headers are too large.");

        var headerText = Encoding.ASCII.GetString(bytes.ToArray());
        var headerEnd = headerText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0)
            return ("", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        var lines = headerText[..headerEnd].Split("\r\n");
        if (lines.Length == 0)
            return ("", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrEmpty(line))
                continue;

            var index = line.IndexOf(':');
            if (index <= 0)
                continue;

            var name = line[..index].Trim();
            var value = line[(index + 1)..].Trim();
            headers[name] = value;
        }

        return (lines[0], headers);
    }

    private static bool EndsWithHeaderTerminator(List<byte> bytes)
    {
        var count = bytes.Count;
        return count >= 4 &&
               bytes[count - 4] == '\r' &&
               bytes[count - 3] == '\n' &&
               bytes[count - 2] == '\r' &&
               bytes[count - 1] == '\n';
    }

    private static async Task<(string Body, bool TooLarge)> ReadBodyAsync(NetworkStream stream,
        Dictionary<string, string> headers, CancellationToken cancellationToken)
    {
        if (!headers.TryGetValue("Content-Length", out var contentLengthValue) ||
            !int.TryParse(contentLengthValue, out var contentLength) ||
            contentLength <= 0)
            return ("", false);

        if (contentLength > MaxBodyBytes)
            return ("", true);

        var buffer = new byte[contentLength];
        var offset = 0;
        while (offset < contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, contentLength - offset), cancellationToken);
            if (read == 0)
                break;

            offset += read;
        }

        return (Encoding.UTF8.GetString(buffer, 0, offset), false);
    }

    private static async Task SendContinueAsync(NetworkStream stream)
    {
        var responseBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
        await stream.WriteAsync(responseBytes, 0, responseBytes.Length);
        await stream.FlushAsync();
    }

    private async Task SendHeaderOnlyResponseAsync(NetworkStream stream, int statusCode, string statusText,
        Dictionary<string, string>? extraHeaders = null)
    {
        await SendResponseAsync(stream, statusCode, statusText, "text/plain; charset=\"utf-8\"", "",
            extraHeaders, includeBody: false);
    }

    private async Task SendResponseAsync(NetworkStream stream, int statusCode, string statusText, string contentType,
        string body, Dictionary<string, string>? extraHeaders = null, bool includeBody = true)
    {
        var bodyBytes = includeBody ? Encoding.UTF8.GetBytes(body) : [];
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {statusText}\r\n");
        sb.Append($"SERVER: {ServerHeader}\r\n");
        sb.Append($"CONTENT-TYPE: {contentType}\r\n");
        sb.Append($"CONTENT-LENGTH: {bodyBytes.Length}\r\n");
        sb.Append("CONNECTION: close\r\n");

        if (extraHeaders != null)
        {
            foreach (var header in extraHeaders)
                sb.Append($"{header.Key}: {header.Value}\r\n");
        }

        sb.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, 0, headerBytes.Length);

        if (includeBody && bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);

        await stream.FlushAsync();
    }

    private static int ParseTimeout(string timeout)
    {
        if (timeout.StartsWith("Second-", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(timeout.AsSpan(7), out var seconds))
            return seconds;

        return 1800;
    }

    public static string GetBestLocalIpAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint && !IPAddress.IsLoopback(endPoint.Address))
                return endPoint.Address.ToString();
        }
        catch
        {
        }

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                foreach (var unicast in ni.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(unicast.Address))
                    {
                        return unicast.Address.ToString();
                    }
                }
            }
        }
        catch
        {
        }

        return "127.0.0.1";
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
