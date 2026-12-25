using System.Net.NetworkInformation;

namespace PlayerDlna;

public sealed record NetworkAdapterInfo(string Name, string Address, NetworkInterfaceType Type, OperationalStatus Status);

// Thin view over the machine's IPv4 adapters: what the user can pick from and what is currently
// usable. VPN and virtual adapters produce extra addresses that are useless for casting, so the
// auto pick prefers the address towards the default gateway.
public static class NetworkAdapters
{
    public static List<NetworkAdapterInfo> ListIpv4()
    {
        var adapters = new List<NetworkAdapterInfo>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicast in ni.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                        !System.Net.IPAddress.IsLoopback(unicast.Address))
                    {
                        adapters.Add(new NetworkAdapterInfo(ni.Name, unicast.Address.ToString(), ni.NetworkInterfaceType, ni.OperationalStatus));
                    }
                }
            }
        }
        catch
        {
        }

        return adapters.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool HasIpv4Address(string address)
    {
        return ListIpv4().Any(a => a.Address.Equals(address, StringComparison.OrdinalIgnoreCase) && a.Status == OperationalStatus.Up);
    }

    public static string? PickBest()
    {
        NetworkAdapterInfo? best = null;
        var bestScore = -1;

        foreach (var adapter in ListIpv4().Where(a => a.Status == OperationalStatus.Up))
        {
            var score = adapter.Type switch
            {
                NetworkInterfaceType.Ethernet => 30,
                NetworkInterfaceType.Wireless80211 => 20,
                NetworkInterfaceType.GigabitEthernet => 30,
                _ => 0
            };
            if (score > bestScore)
            {
                best = adapter;
                bestScore = score;
            }
        }

        return best?.Address;
    }
}
