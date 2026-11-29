using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal static class LocalNetworkMacResolver
{
    public static string? Resolve(string targetIpAddress)
    {
        if (!IPAddress.TryParse(targetIpAddress, out var target) || target.AddressFamily != AddressFamily.InterNetwork)
            return null;

        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToList();

        foreach (var adapter in adapters)
        {
            var localAddress = adapter.GetIPProperties().UnicastAddresses
                .FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork && x.Address.Equals(target));
            if (localAddress is null) continue;
            var localMac = Convert.ToHexString(adapter.GetPhysicalAddress().GetAddressBytes());
            return localMac.Length == 12 ? localMac : null;
        }

        if (!OperatingSystem.IsWindows()) return null;
        foreach (var adapter in adapters)
        {
            foreach (var localAddress in adapter.GetIPProperties().UnicastAddresses
                         .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                if (!IsSameSubnet(localAddress.Address, target, localAddress.PrefixLength)) continue;
                var resolved = SendArp(target, localAddress.Address);
                if (resolved is not null) return resolved;
            }
        }
        return null;
    }

    private static string? SendArp(IPAddress target, IPAddress source)
    {
        var macBytes = new byte[6];
        var length = (uint)macBytes.Length;
        var targetValue = BitConverter.ToUInt32(target.GetAddressBytes(), 0);
        var sourceValue = BitConverter.ToUInt32(source.GetAddressBytes(), 0);
        var result = SendARP(targetValue, sourceValue, macBytes, ref length);
        return result == 0 && length >= 6 ? Convert.ToHexString(macBytes.AsSpan(0, 6)) : null;
    }

    private static bool IsSameSubnet(IPAddress left, IPAddress right, int prefixLength)
    {
        var leftBytes = left.GetAddressBytes();
        var rightBytes = right.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;
        for (var i = 0; i < fullBytes; i++)
            if (leftBytes[i] != rightBytes[i]) return false;
        if (remainingBits == 0) return true;
        var mask = (byte)(0xFF << (8 - remainingBits));
        return (leftBytes[fullBytes] & mask) == (rightBytes[fullBytes] & mask);
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destinationIp, uint sourceIp, byte[] macAddress, ref uint physicalAddressLength);
}
