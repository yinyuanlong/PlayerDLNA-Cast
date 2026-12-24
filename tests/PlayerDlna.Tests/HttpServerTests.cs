using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using PlayerDlna.Dlna;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Tests;

public class HttpServerTests : IDisposable
{
    private readonly EventManager _eventManager = new();
    private readonly SoapHandler _soap = new();
    private readonly AVTransportService _transport = new();
    private readonly List<HttpServer> _servers = [];
    private readonly List<string> _log = [];

    public HttpServerTests()
    {
        _soap.RegisterService(_transport);
        _eventManager.RegisterStateProvider("AVTransport", () => _transport.GetStateVariables());
    }

    private HttpServer Start()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var server = new HttpServer("127.0.0.1", port, _soap, _eventManager, [_transport], "<root><device/></root>", _log.Add);
        server.Start();
        _servers.Add(server);
        return server;
    }

    private static async Task<string> SendAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));

        // The server answers and closes the connection, so reading to the end is the response.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
        return await reader.ReadToEndAsync(deadline.Token);
    }

    // Accepts one NOTIFY from the renderer, answers 200 (the renderer waits for that) and returns
    // the whole request as text.
    private static async Task<string> AcceptNotifyAsync(TcpListener callback)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var renderer = await callback.AcceptTcpClientAsync(deadline.Token);
        var stream = renderer.GetStream();
        using var request = new MemoryStream();
        var chunk = new byte[4096];

        while (!IsComplete(request.ToArray()))
        {
            var read = await stream.ReadAsync(chunk, deadline.Token);
            if (read == 0)
                break;

            request.Write(chunk, 0, read);
        }

        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
        return Encoding.UTF8.GetString(request.ToArray());
    }

    private static bool IsComplete(byte[] request)
    {
        var head = Encoding.ASCII.GetString(request);
        var headerEnd = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0)
            return false;

        var match = Regex.Match(head[..headerEnd], @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase);
        var contentLength = match.Success ? int.Parse(match.Groups[1].Value) : 0;
        return request.Length >= headerEnd + 4 + contentLength;
    }

    [Fact]
    public async Task ServesTheDeviceDescription()
    {
        var server = Start();

        var response = await SendAsync(server.Port, "GET /description.xml HTTP/1.1\r\nHOST: 127.0.0.1\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 200 OK", response);
        Assert.Contains("<root><device/></root>", response);
    }

    [Fact]
    public async Task OversizedBodiesAreRejectedWithoutBeingRead()
    {
        var server = Start();

        var response = await SendAsync(server.Port,
            "POST /AVTransport/control HTTP/1.1\r\nHOST: 127.0.0.1\r\nContent-Length: 2097152\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 413", response);
        Assert.Contains("larger than", _log.Single(line => line.Contains("larger than", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SubscriptionReturnsASidAndDeliversTheInitialEvent()
    {
        var server = Start();
        using var callback = new TcpListener(IPAddress.Loopback, 0);
        callback.Start();
        var callbackPort = ((IPEndPoint)callback.LocalEndpoint).Port;

        var response = await SendAsync(server.Port,
            $"SUBSCRIBE /AVTransport/event HTTP/1.1\r\nHOST: 127.0.0.1:{server.Port}\r\n" +
            $"CALLBACK: <http://127.0.0.1:{callbackPort}/cb>\r\nNT: upnp:event\r\nTIMEOUT: Second-1800\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 200 OK", response);
        var sid = Regex.Match(response, @"SID:\s*(uuid:\S+)", RegexOptions.IgnoreCase).Groups[1].Value;
        Assert.StartsWith("uuid:", sid);

        var notify = await AcceptNotifyAsync(callback);
        Assert.Contains("NOTIFY /cb HTTP/1.1", notify);
        Assert.Contains($"SID: {sid}", notify);
        Assert.Contains("SEQ: 0", notify);
        Assert.Contains("<TransportState>NO_MEDIA_PRESENT</TransportState>", notify);
    }

    [Fact]
    public async Task RenewingAnUnknownSubscriptionIsRejectedSoTheControllerSubscribesAgain()
    {
        var server = Start();

        var response = await SendAsync(server.Port,
            "SUBSCRIBE /AVTransport/event HTTP/1.1\r\nHOST: 127.0.0.1\r\n" +
            "SID: uuid:00000000-0000-0000-0000-000000000000\r\nTIMEOUT: Second-1800\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 412", response);
    }

    [Fact]
    public async Task SurvivesEmptyAndMalformedRequests()
    {
        var server = Start();

        _ = await SendAsync(server.Port, "\r\n\r\n");
        _ = await SendAsync(server.Port, "GARBAGE\r\n\r\n");
        _ = await SendAsync(server.Port, "POST /AVTransport/control HTTP/1.1\r\nHOST: x\r\nContent-Length: 5\r\n\r\n<?xml");

        var response = await SendAsync(server.Port, "GET /description.xml HTTP/1.1\r\nHOST: 127.0.0.1\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200 OK", response);
    }

    public void Dispose()
    {
        foreach (var server in _servers)
            server.Dispose();

        _eventManager.Dispose();
    }
}
