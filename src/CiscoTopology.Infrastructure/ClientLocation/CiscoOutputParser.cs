using System.Net;
using System.Text.RegularExpressions;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal static partial class CiscoOutputParser
{
    public static bool TryNormalizeTarget(string target, out string? ipAddress, out string? macAddress)
    {
        target = target.Trim();
        // IPAddress.TryParse also accepts legacy undotted integer/octal input. A numeric-only
        // twelve-digit string is a valid MAC and must not be interpreted as a noncanonical IP.
        if (IPAddress.TryParse(target, out var ip) &&
            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
            StringComparer.Ordinal.Equals(target, ip.ToString()))
        {
            ipAddress = ip.ToString();
            macAddress = null;
            return true;
        }

        if (!MacInputRegex().IsMatch(target))
        {
            ipAddress = null;
            macAddress = null;
            return false;
        }

        var hex = NonHexRegex().Replace(target, string.Empty).ToUpperInvariant();
        ipAddress = null;
        macAddress = hex.Length == 12 ? hex : null;
        return macAddress is not null;
    }

    public static string ParseHostname(string output, string fallback) =>
        Match(output, @"(?mi)^hostname\s+(\S+)") ?? fallback;

    public static string ParseDeviceDetails(string output)
    {
        var model = Match(output, @"(?mi)^Model (?:number|Number)\s*:\s*(\S+)")
                    ?? Match(output, @"(?mi)^cisco\s+(\S+)\s+\(.+?\) processor");
        var version = Match(output, @"(?mi)\bVersion\s+([^,\r\n]+)");
        var serial = Match(output, @"(?mi)^System [Ss]erial [Nn]umber\s*:\s*(\S+)")
                     ?? Match(output, @"(?mi)^Processor board ID\s+(\S+)");
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(model)) parts.Add($"Model: {model.Trim()}");
        if (!string.IsNullOrWhiteSpace(version)) parts.Add($"IOS: {version.Trim()}");
        if (!string.IsNullOrWhiteSpace(serial)) parts.Add($"Serial: {serial.Trim()}");
        return string.Join(" | ", parts);
    }

    public static string? ParseArpMac(string output, string ipAddress) =>
        PortLocationPolicy.UniqueMac(ParseIpMacBindings(output)
            .Where(x => x.IpAddress == ipAddress).Select(x => x.MacAddress), out _);

    public static bool IsMacTableOutput(string output) =>
        Regex.IsMatch(output, @"(?im)^\s*(?:(?:vlan\s+)?mac address\s+type\s+ports?\b|(?:dynamic\s+)?mac address table\s*$|total mac addresses for this criterion\s*:)") ||
        ParseAllMacTable(output).Count > 0;

    public static IReadOnlyCollection<MacTableEntry> ParseMacTable(string output, string macAddress)
    {
        var result = new List<MacTableEntry>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var foundMac = MacRegex().Match(line);
            if (!foundMac.Success || !NormalizeMac(foundMac.Value).Equals(macAddress, StringComparison.OrdinalIgnoreCase)) continue;
            var columns = ColumnsRegex().Split(line.Trim());
            if (columns.Length < 4) continue;
            var vlan = columns[0];
            var port = columns[^1];
            if (port is "CPU" or "Router" or "Switch") continue;
            result.Add(new(vlan, port));
        }
        return result.Distinct().ToList();
    }

    public static IReadOnlyCollection<FullMacTableEntry> ParseAllMacTable(string output)
    {
        var result = new List<FullMacTableEntry>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var foundMac = MacRegex().Match(line);
            if (!foundMac.Success) continue;
            var columns = ColumnsRegex().Split(line.Trim());
            if (columns.Length < 4) continue;
            var port = columns[^1];
            if (port is "CPU" or "Router" or "Switch") continue;
            var normalizedMac = NormalizeMac(foundMac.Value);
            if (normalizedMac.Length != 12) continue;
            result.Add(new(columns[0], port, normalizedMac));
        }
        return result.Distinct().ToList();
    }

    public static IReadOnlyCollection<string> ParseCdpNeighborIps(string output) =>
        ParseCdpNeighbors(output).Select(x => x.IpAddress).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyCollection<CdpNeighbor> ParseCdpNeighbors(string output)
    {
        var result = new List<CdpNeighbor>();
        foreach (var block in CdpBlockRegex().Split(output))
        {
            var ip = Match(block, @"(?mi)(?:IP address|IPv4 Address):\s*(\d{1,3}(?:\.\d{1,3}){3})");
            var localInterface = Match(block, @"(?mi)^Interface:\s*([^,]+)");
            var remoteInterface =
                Match(block, @"(?mi)(?:^|,\s*)Port\s+ID\s*(?:\(outgoing\s+port\))?\s*:\s*(\S.*)$")?.Trim() ??
                Match(block, @"(?mi)^(?:Remote|Neighbor)\s+(?:Port|Interface)(?:\s+ID)?\s*:\s*(\S.*)$")?.Trim();
            if (ip is not null && localInterface is not null && IPAddress.TryParse(ip, out _))
                result.Add(new(ip, localInterface.Trim(), remoteInterface));
        }
        return result;
    }

    public static IReadOnlyCollection<EtherChannelBundle> ParseEtherChannelSummary(string output)
    {
        var result = new List<EtherChannelBundle>();
        string? currentName = null;
        var members = new List<string>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var header = Regex.Match(line,
                @"^\s*\d+\s+(Po\d+)\([^)]+\)\s+(?:\S+|-)\s*(.*)$",
                RegexOptions.IgnoreCase);
            if (header.Success)
            {
                AddCurrent();
                currentName = header.Groups[1].Value;
                members.AddRange(ParseEtherChannelMembers(header.Groups[2].Value));
                continue;
            }

            if (currentName is not null)
                members.AddRange(ParseEtherChannelMembers(line));
        }
        AddCurrent();
        return result;

        void AddCurrent()
        {
            if (currentName is not null && members.Count > 0)
                result.Add(new(currentName, members.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
            members.Clear();
        }
    }

    private static IEnumerable<string> ParseEtherChannelMembers(string value) =>
        Regex.Matches(value, @"\b([A-Za-z]+\d+(?:/\d+)+)\([A-Za-z]+\)", RegexOptions.IgnoreCase)
            .Select(match => match.Groups[1].Value);

    public static IReadOnlyCollection<IpMacBinding> ParseIpMacBindings(string output)
    {
        var result = new List<IpMacBinding>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var ipMatch = Ipv4Regex().Match(line);
            var macMatch = MacRegex().Match(line);
            if (!ipMatch.Success || !macMatch.Success || !IPAddress.TryParse(ipMatch.Value, out _)) continue;
            var mac = NormalizeMac(macMatch.Value);
            if (mac.Length == 12) result.Add(new(ipMatch.Value, mac));
        }
        return result.Distinct().ToList();
    }

    public static string ParseInterfaceMode(string output) =>
        Match(output, @"(?mi)^Operational Mode:\s*(.+)$")?.Trim() ?? "unknown";

    public static string ToCiscoMac(string macAddress) =>
        $"{macAddress[..4]}.{macAddress[4..8]}.{macAddress[8..12]}".ToLowerInvariant();

    public static string FormatMac(string macAddress) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => macAddress.Substring(i * 2, 2)));

    private static string NormalizeMac(string value) => NonHexRegex().Replace(value, string.Empty).ToUpperInvariant();
    private static string? Match(string input, string pattern)
    {
        var match = Regex.Match(input, pattern);
        return match.Success ? match.Groups[1].Value : null;
    }

    internal sealed record MacTableEntry(string Vlan, string InterfaceName);
    internal sealed record FullMacTableEntry(string Vlan, string InterfaceName, string MacAddress);
    internal sealed record CdpNeighbor(string IpAddress, string LocalInterface, string? RemoteInterface);
    internal sealed record EtherChannelBundle(string Name, IReadOnlyCollection<string> Members);
    internal sealed record IpMacBinding(string IpAddress, string MacAddress);

    [GeneratedRegex("[^0-9A-Fa-f]")]
    private static partial Regex NonHexRegex();
    [GeneratedRegex(@"(?i)^(?:[0-9a-f]{12}|(?:[0-9a-f]{4}\.){2}[0-9a-f]{4}|(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2})$")]
    private static partial Regex MacInputRegex();
    [GeneratedRegex(@"(?i)(?:[0-9a-f]{4}\.){2}[0-9a-f]{4}|(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}")]
    private static partial Regex MacRegex();
    [GeneratedRegex(@"\s+")]
    private static partial Regex ColumnsRegex();
    [GeneratedRegex(@"(?im)(?:IP address|IPv4 Address)\s*:\s*(\d{1,3}(?:\.\d{1,3}){3})")]
    private static partial Regex NeighborIpRegex();
    [GeneratedRegex(@"(?m)^-+\s*$")]
    private static partial Regex CdpBlockRegex();
    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex Ipv4Regex();
}
