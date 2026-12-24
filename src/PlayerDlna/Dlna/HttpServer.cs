using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Diagnostics;
using System.Text;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Dlna;

public class HttpServer : IDisposable
{
    private const string ServerHeader = "Microsoft-Windows/10.0 UPnP/1.0 PlayerDlna/1.0";

    private readonly SoapHandler _soapHandler;
    private readonly EventManager _eventManager;
    private readonly Dictionary<string, IUpnpService> _services;
    private readonly string _deviceDescription;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string> _log;
    private readonly TcpListener _listener;
    private readonly bool _enableTrace;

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
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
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
                // Dispose() stops the listener right after cancelling; that is a normal shutdown, not an error.
                if (_cts.IsCancellationRequested)
                    break;

                _log($"HTTP listen error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var stream = client.GetStream();

            var (requestLine, headers) = await ReadRequestHeadersAsync(stream, _cts.Token);
            TraceTiming(stopwatch, "request headers read");
            if (string.IsNullOrWhiteSpace(requestLine))
                return;

            var parts = requestLine.Split(' ');
            if (parts.Length < 2)
                return;

            var method = parts[0].ToUpperInvariant();
            var path = parts[1];
            var remoteEp = client.Client.RemoteEndPoint;

            _log($">>> {method} {path} from {remoteEp}");
            TraceRequestHeaders(headers);

            if (headers.TryGetValue("Expect", out var expect) &&
                expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                await SendContinueAsync(stream);
                TraceTiming(stopwatch, "100 Continue sent");
            }

            var body = await ReadBodyAsync(stream, headers, _cts.Token);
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
        catch (Exception ex)
        {
            _log($"Request error: {ex.Message}");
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

        if (!string.IsNullOrEmpty(sid))
        {
            await SendHeaderOnlyResponseAsync(stream, 200, "OK", new Dictionary<string, string>
            {
                ["SID"] = sid,
                ["TIMEOUT"] = $"Second-{timeout}"
            });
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
            await SendHeaderOnlyResponseAsync(stream, 412, "Precondition Failed");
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

    private static async Task<string> ReadBodyAsync(NetworkStream stream, Dictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        if (!headers.TryGetValue("Content-Length", out var contentLengthValue) ||
            !int.TryParse(contentLengthValue, out var contentLength) ||
            contentLength <= 0)
            return "";

        var buffer = new byte[contentLength];
        var offset = 0;
        while (offset < contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, contentLength - offset), cancellationToken);
            if (read == 0)
                break;
            offset += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, offset);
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
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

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
