using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SendLocal.Core;

public sealed record LocalAddress(IPAddress Address, string NetworkName);

public static class LocalNetwork
{
    /// <summary>True for loopback, RFC 1918, link-local and CGNAT (used by Tailscale) IPv4 addresses.</summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] switch
        {
            10 or 127 => true,
            172 => b[1] is >= 16 and <= 31,
            192 => b[1] == 168,
            169 => b[1] == 254,
            100 => b[1] is >= 64 and <= 127,
            _ => false,
        };
    }

    /// <summary>This machine's addresses on networks that have a gateway (its Wi-Fi or cable connection).</summary>
    public static IReadOnlyList<IPAddress> GetAddresses() =>
        [.. ActiveAddresses()
            .Where(a => a.HasGateway)
            .Select(a => a.Info.Address)];

    /// <summary>
    /// Every private address another device might use, best guess first. Networks without a gateway are included
    /// because that is what this PC's own mobile hotspot looks like.
    /// </summary>
    public static IReadOnlyList<LocalAddress> GetReachableAddresses() =>
        [.. ActiveAddresses()
            .Where(a => IsLocal(a.Info.Address) && a.Info.Address.GetAddressBytes()[0] != 169)
            .OrderByDescending(a => a.HasGateway)
            .Select(a => new LocalAddress(a.Info.Address, a.Name))];

    /// <summary>The directed broadcast address of every subnet this machine is attached to.</summary>
    public static IReadOnlyList<IPAddress> GetBroadcastAddresses() =>
        [.. ActiveAddresses()
            .Where(a => a.Info.PrefixLength is > 0 and < 31)
            .Select(a => ToBroadcast(a.Info.Address, a.Info.PrefixLength))
            .Distinct()];

    internal static IPAddress ToBroadcast(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        for (var bit = prefixLength; bit < 32; bit++)
            bytes[bit / 8] |= (byte)(0x80 >> (bit % 8));
        return new IPAddress(bytes);
    }

    private static IEnumerable<(UnicastIPAddressInformation Info, bool HasGateway, string Name)> ActiveAddresses()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var properties = nic.GetIPProperties();
            var hasGateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
            foreach (var info in properties.UnicastAddresses)
                if (info.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return (info, hasGateway, nic.Name);
        }
    }
}
