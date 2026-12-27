using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using PlayerDlna.Dlna;

namespace PlayerDlna.Tests;

// These tests start the real renderer on this machine's network stack (TCP 9199, UDP 1900
// multicast). They are skipped unless PLAYERDLNA_NETWORK_TESTS=1 is set, and must not run while
// the PlayerDlna app itself is running.
public sealed class NetworkFactAttribute : FactAttribute
{
    public NetworkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PLAYERDLNA_NETWORK_TESTS") != "1")
            Skip = "Uses real sockets and multicast on this machine. Set PLAYERDLNA_NETWORK_TESTS=1 to run.";
    }
}

public class DmrDeviceNetworkTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly MethodInfo OnAvailabilityChanged = typeof(DmrDevice).GetMethod("OnNetworkAvailabilityChanged", Private)!;
    private static readonly FieldInfo LifecycleLockField = typeof(DmrDevice).GetField("_lifecycleLock", Private)!;

    // The argument class only has an internal constructor.
    private static NetworkAvailabilityEventArgs AvailabilityArgs(bool isAvailable) =>
        (NetworkAvailabilityEventArgs)Activator.CreateInstance(
            typeof(NetworkAvailabilityEventArgs), BindingFlags.Instance | BindingFlags.NonPublic, null, [isAvailable], null)!;

    private sealed class DeviceUnderTest : IDisposable
    {
        public DmrDevice Device { get; } = new("PlayerDlna tests");
        public ConcurrentQueue<DmrServiceState> States { get; } = new();
        public ConcurrentQueue<string> Log { get; } = new();
        public int CallbacksUnderLock;

        public string Endpoint => Device.IpAddress is null ? "" : $"{Device.IpAddress}:{Device.Port}";

        public DeviceUnderTest()
        {
            var lifecycleLock = LifecycleLockField.GetValue(Device)!;
            Device.Log += line =>
            {
                Log.Enqueue(line);
                if (Monitor.IsEntered(lifecycleLock))
                    Interlocked.Increment(ref CallbacksUnderLock);
            };
            Device.ServiceStateChanged += state =>
            {
                States.Enqueue(state);
                if (Monitor.IsEntered(lifecycleLock))
                    Interlocked.Increment(ref CallbacksUnderLock);
            };
        }

        public int Count(DmrServiceState state) => States.Count(s => s == state);

        public bool WaitFor(Func<bool> condition, int seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;

                Thread.Sleep(50);
            }

            return condition();
        }

        public void Availability(bool isAvailable) => OnAvailabilityChanged.Invoke(Device, [null, AvailabilityArgs(isAvailable)]);

        public void Dispose() => Device.Dispose();
    }

    [NetworkFact]
    public void StartReachesReadyAndServesTheDescription()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();

        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));

        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var response = http.GetAsync($"http://{test.Endpoint}/description.xml").GetAwaiter().GetResult();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("MediaRenderer", response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    [NetworkFact]
    public void ConnectionLostAndRestoredRebuildsTheServiceOnce()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));
        var endpoint = test.Endpoint;

        test.Availability(isAvailable: false);

        Assert.Contains(DmrServiceState.WaitingForNetwork, test.States);
        Assert.False(IsPortOpen(endpoint), "the listener must be closed while the network is reported down");

        test.Availability(isAvailable: true);

        Assert.True(test.WaitFor(() => test.Count(DmrServiceState.Ready) == 2, 6), string.Join(" | ", test.Log));
        Assert.True(test.WaitFor(() => IsPortOpen(endpoint), 3), "the service must listen again after the network is back");
        Assert.Equal(1, test.Count(DmrServiceState.WaitingForNetwork));
        Assert.Contains(test.Log, line => line.Contains("Network recovered, DLNA service restarted", StringComparison.Ordinal));
    }

    [NetworkFact]
    public async Task BurstsOfStateChangesReachSubscribersAsOneNotificationWithTheLatestState()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));

        using var callback = new TcpListener(IPAddress.Loopback, 0);
        callback.Start();
        var callbackPort = ((IPEndPoint)callback.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));

        var notifications = new ConcurrentQueue<string>();
        var acceptLoop = Task.Run(async () =>
        {
            while (!deadline.IsCancellationRequested)
            {
                using var renderer = await callback.AcceptTcpClientAsync(deadline.Token);
                var request = await ReadRequestAsync(renderer, deadline.Token);
                await renderer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), deadline.Token);
                notifications.Enqueue(request);
            }
        });

        var subscribe = await SendAsync(test.Endpoint,
            $"SUBSCRIBE /AVTransport/event HTTP/1.1\r\nHOST: {test.Endpoint}\r\n" +
            $"CALLBACK: <http://127.0.0.1:{callbackPort}/cb>\r\nNT: upnp:event\r\nTIMEOUT: Second-1800\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200", subscribe);

        Assert.True(await Task.Run(() => test.WaitFor(() => notifications.Count >= 1, 5)), "the initial event must arrive");
        await Task.Delay(600);

        var before = notifications.Count;
        for (var i = 0; i < 6; i++)
        {
            test.Device.UpdateTransportState(i % 2 == 0 ? "TRANSITIONING" : "PLAYING");
            Thread.Sleep(20);
        }

        await Task.Delay(1500);

        var burst = notifications.Skip(before).ToList();
        Assert.Single(burst);
        // LastChange values are XML-escaped inside the property set; the plain TransportState
        // property carries the final state of the burst unescaped.
        Assert.Contains("<TransportState>PLAYING</TransportState>", burst[0]);
        Assert.Contains("SEQ: 1", burst[0]);

        await deadline.CancelAsync();
        try
        {
            await acceptLoop;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [NetworkFact]
    public void RepeatedSignalsLeaveASettledServiceAlone()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));
        var endpoint = test.Endpoint;

        test.Availability(isAvailable: true);
        test.Availability(isAvailable: true);
        Thread.Sleep(1500);

        Assert.Equal(1, test.Count(DmrServiceState.Ready));
        Assert.Equal(0, test.Count(DmrServiceState.WaitingForNetwork));
        Assert.True(IsPortOpen(endpoint), "a repeated \"up\" signal must not restart the listener");
        Assert.DoesNotContain(test.Log, line => line.Contains("restarted", StringComparison.Ordinal));

        test.Availability(isAvailable: false);
        test.Availability(isAvailable: false);

        Assert.Equal(1, test.Count(DmrServiceState.WaitingForNetwork));
        Assert.False(IsPortOpen(endpoint), "the listener must be closed while the network is reported down");
    }

    [NetworkFact]
    public void TheProbeRestartsTheServiceWithoutAnUpSignal()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));

        // Only the "down" signal is delivered. The test machine is really online, so the periodic
        // probe has to notice that on its own.
        test.Availability(isAvailable: false);
        Assert.Contains(DmrServiceState.WaitingForNetwork, test.States);

        Assert.True(test.WaitFor(() => test.Count(DmrServiceState.Ready) == 2, 12), string.Join(" | ", test.Log));
    }

    [NetworkFact]
    public void DisposeWhileWaitingForTheNetworkDoesNotBringTheServiceBack()
    {
        var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));
        var endpoint = test.Endpoint;

        test.Availability(isAvailable: false);
        Assert.Contains(DmrServiceState.WaitingForNetwork, test.States);

        test.Dispose();
        Thread.Sleep(6500);

        Assert.False(IsPortOpen(endpoint));
        Assert.Equal(0, Volatile.Read(ref test.CallbacksUnderLock));
    }

    [NetworkFact]
    public void CallbacksAreNeverRaisedWhileTheLifecycleLockIsHeld()
    {
        using var test = new DeviceUnderTest();
        test.Device.Start();
        Assert.True(test.WaitFor(() => test.States.Contains(DmrServiceState.Ready), 6), string.Join(" | ", test.Log));

        test.Availability(isAvailable: false);
        test.Availability(isAvailable: true);
        Assert.True(test.WaitFor(() => test.Count(DmrServiceState.Ready) == 2, 6), string.Join(" | ", test.Log));

        Assert.Equal(0, Volatile.Read(ref test.CallbacksUnderLock));
    }

    private static bool IsPortOpen(string endpoint)
    {
        if (string.IsNullOrEmpty(endpoint))
            return false;

        var parts = endpoint.Split(':');
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync(parts[0], int.Parse(parts[1])).Wait(700) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> SendAsync(string endpoint, string request)
    {
        var parts = endpoint.Split(':');
        using var client = new TcpClient();
        await client.ConnectAsync(parts[0], int.Parse(parts[1]));
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return await reader.ReadToEndAsync(deadline.Token);
    }

    private static async Task<string> ReadRequestAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var stream = client.GetStream();
        using var request = new MemoryStream();
        var chunk = new byte[4096];

        while (true)
        {
            var bytes = request.ToArray();
            var head = Encoding.ASCII.GetString(bytes);
            var headerEnd = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0)
            {
                var match = Regex.Match(head[..headerEnd], @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase);
                var contentLength = match.Success ? int.Parse(match.Groups[1].Value) : 0;
                if (bytes.Length >= headerEnd + 4 + contentLength)
                    break;
            }

            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
                break;

            request.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(request.ToArray());
    }
}
