using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PlayerDlna.ControllerSim;

internal static class Ssdp
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.255.250");

    internal sealed record Responder(string Location, string Usn, string SearchTarget);

    internal sealed record Discovery(List<Responder> Responders, bool MulticastAnswered, bool UnicastAnswered);

    /// Sends M-SEARCH to the multicast group and, when a unicast target is given, directly to that
    /// address as well: controllers use both ways to find cached renderers.
    public static async Task<Discovery> DiscoverAsync(TimeSpan timeout, string? unicastTo = null)
    {
        var byMulticast = await SearchAsync(new IPEndPoint(MulticastAddress, 1900), timeout);
        var byUnicast = unicastTo is null ? [] : await SearchAsync(new IPEndPoint(IPAddress.Parse(unicastTo), 1900), timeout);

        var merged = byMulticast.Concat(byUnicast)
            .GroupBy(r => (r.Location, r.Usn, r.SearchTarget))
            .Select(g => g.First())
            .ToList();

        return new Discovery(merged, byMulticast.Count > 0, byUnicast.Count > 0);
    }

    private static async Task<List<Responder>> SearchAsync(IPEndPoint target, TimeSpan timeout)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var request = "M-SEARCH * HTTP/1.1\r\n" +
                      $"HOST: {target}\r\n" +
                      "MAN: \"ssdp:discover\"\r\n" +
                      "MX: 1\r\n" +
                      "ST: ssdp:all\r\n" +
                      "\r\n";
        var bytes = Encoding.ASCII.GetBytes(request);
        await udp.SendAsync(bytes, bytes.Length, target);

        // The asynchronous receive ignores ReceiveTimeout, so the deadline is enforced by cancellation.
        using var deadline = new CancellationTokenSource(timeout);
        var found = new List<Responder>();
        while (true)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(deadline.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            var text = Encoding.ASCII.GetString(result.Buffer);
            var location = Header(text, "LOCATION");
            if (location is null)
                continue;

            found.Add(new Responder(location, Header(text, "USN") ?? "", Header(text, "ST") ?? ""));
        }

        return found;
    }

    internal static string? Header(string message, string name)
    {
        foreach (var line in message.Split("\r\n"))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || !line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;

            return line[(colon + 1)..].Trim();
        }

        return null;
    }
}
