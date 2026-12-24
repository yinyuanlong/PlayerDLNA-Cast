using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace PlayerDlna.ControllerSim;

/// Receives GENA events from the renderer on a local HTTP endpoint, the way a controller app does.
internal sealed class EventSubscriber : IAsyncDisposable
{
    private static readonly XNamespace EventNs = "urn:schemas-upnp-org:event-1-0";

    internal sealed record ReceivedEvent(
        string Path,
        int Seq,
        IReadOnlyDictionary<string, string> Properties,
        IReadOnlyDictionary<string, string> LastChange,
        DateTimeOffset ReceivedAt);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly ConcurrentQueue<ReceivedEvent> _events = new();

    public Uri CallbackBase { get; }

    private EventSubscriber(TcpListener listener, Uri callbackBase)
    {
        _listener = listener;
        CallbackBase = callbackBase;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static EventSubscriber Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new EventSubscriber(listener, new Uri($"http://127.0.0.1:{port}/"));
    }

    public IReadOnlyList<ReceivedEvent> EventsFor(string path) =>
        _events.Where(e => e.Path == path).ToList();

    // Take a mark before triggering something; WaitForEventAsync then only accepts later events.
    public DateTimeOffset Mark() => DateTimeOffset.UtcNow;

    public Task<ReceivedEvent?> WaitForEventAsync(string path, DateTimeOffset since, TimeSpan timeout) =>
        WaitUntilAsync(() => _events.FirstOrDefault(e => e.Path == path && e.ReceivedAt >= since), timeout);

    public async Task<(int Status, string Sid)> SubscribeAsync(string eventUrl, string callbackPath, int timeoutSeconds = 1800)
    {
        var callback = new Uri(CallbackBase, callbackPath);
        var (status, headers) = await SendRequestAsync(eventUrl, "SUBSCRIBE",
            $"CALLBACK: <{callback}>",
            "NT: upnp:event",
            $"TIMEOUT: Second-{timeoutSeconds}");
        return (status, headers.GetValueOrDefault("SID", ""));
    }

    public async Task<(int Status, IReadOnlyDictionary<string, string> Headers)> RenewAsync(string eventUrl, string sid, int timeoutSeconds = 1800)
    {
        var (status, headers) = await SendRequestAsync(eventUrl, "SUBSCRIBE", $"SID: {sid}", $"TIMEOUT: Second-{timeoutSeconds}");
        return (status, headers);
    }

    public async Task<int> UnsubscribeAsync(string eventUrl, string sid)
    {
        var (status, _) = await SendRequestAsync(eventUrl, "UNSUBSCRIBE", $"SID: {sid}");
        return status;
    }

    // Speaks plain HTTP to the renderer because SUBSCRIBE/UNSUBSCRIBE are not HttpClient methods.
    private static async Task<(int Status, IReadOnlyDictionary<string, string> Headers)> SendRequestAsync(
        string url, string method, params string[] headers)
    {
        var uri = new Uri(url);
        using var client = new TcpClient();
        await client.ConnectAsync(uri.Host, uri.Port);
        var path = uri.PathAndQuery;
        var request = $"{method} {path} HTTP/1.1\r\nHOST: {uri.Host}:{uri.Port}\r\n" + string.Join("", headers.Select(h => h + "\r\n")) + "\r\n";
        var bytes = Encoding.ASCII.GetBytes(request);
        var stream = client.GetStream();
        await stream.WriteAsync(bytes);
        stream.ReadTimeout = 5000;

        var head = new StringBuilder();
        var buffer = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
                break;

            head.Append((char)buffer[0]);
        }

        var lines = head.ToString().Split("\r\n");
        var status = lines.Length == 0 ? 0 : int.Parse(lines[0].Split(' ')[1]);
        return (status, ParseHeaders(lines));
    }

    private static Dictionary<string, string> ParseHeaders(string[] lines)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        return headers;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => HandleNotifyAsync(client));
        }
    }

    private async Task HandleNotifyAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var head = new StringBuilder();
            var buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    return;

                head.Append((char)buffer[0]);
            }

            var headText = head.ToString();
            var lines = headText.Split("\r\n");
            var path = lines[0].Split(' ')[1];
            var headers = ParseHeaders(lines);
            var contentLength = int.Parse(headers.GetValueOrDefault("CONTENT-LENGTH", "0"));
            var bodyBytes = new byte[contentLength];
            var offset = 0;
            while (offset < contentLength)
            {
                var read = await stream.ReadAsync(bodyBytes, offset, contentLength - offset);
                if (read == 0)
                    break;

                offset += read;
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));

            var body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
            var doc = XDocument.Parse(body);
            var properties = new Dictionary<string, string>();
            var lastChange = new Dictionary<string, string>();

            foreach (var property in doc.Root!.Elements(EventNs + "property"))
            {
                var child = property.Elements().First();
                properties[child.Name.LocalName] = child.Value;

                if (child.Name.LocalName != "LastChange" || string.IsNullOrWhiteSpace(child.Value))
                    continue;

                foreach (var variable in XDocument.Parse(child.Value).Descendants().Where(e => e.Attribute("val") is not null))
                    lastChange[variable.Name.LocalName] = variable.Attribute("val")!.Value;
            }

            _events.Enqueue(new ReceivedEvent(
                path,
                int.Parse(headers.GetValueOrDefault("SEQ", "-1")),
                properties,
                lastChange,
                DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (callback endpoint error: {ex.Message})");
        }
    }

    private static async Task<ReceivedEvent?> WaitUntilAsync(Func<ReceivedEvent?> query, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (query() is { } found)
                return found;

            await Task.Delay(50);
        }

        return query();
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch
        {
        }

        _cts.Dispose();
    }
}
