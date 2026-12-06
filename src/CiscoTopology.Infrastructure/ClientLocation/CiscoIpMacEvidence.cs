using System.Text.RegularExpressions;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal sealed record CiscoIpMacObservation(string IpAddress, string MacAddress,
    string? SwitchIp = null, string? InterfaceName = null, string? Vlan = null)
{
    internal bool IsStatic => InterfaceName is not null;
}

internal sealed record CiscoIpMacResolution(string? MacAddress, bool Conflicting,
    IReadOnlyList<CiscoIpMacObservation> StaticHints)
{
    internal bool Corroborates(string switchIp, string port, string vlan) =>
        StaticHints.Count == 0 || StaticHints.Any(hint =>
            StringComparer.OrdinalIgnoreCase.Equals(hint.SwitchIp, switchIp) &&
            PortLocationPolicy.InterfaceKey(hint.InterfaceName!) == PortLocationPolicy.InterfaceKey(port) &&
            hint.Vlan == vlan);
}

internal static class CiscoIpMacEvidence
{
    internal static IReadOnlyCollection<CiscoIpMacObservation> Read(string switchIp, string? ip,
        Func<string, string> run)
    {
        var scope = ip is null ? "" : $" | include {ip}";
        var arp = run(ip is null ? "show ip arp" : $"show ip arp {ip}");
        if (ip is not null && !Matching(arp).Any())
            arp += "\n" + run($"show ip arp{scope}");

        var result = new List<CiscoIpMacObservation>();
        AddCurrent(Matching(arp));
        if (ip is not null) AddCurrent(Matching(run($"show ip arp vrf all{scope}")));

        // On older IOS the modern SISF command is unavailable. Some releases can return
        // both ACTIVE and INACTIVE rows even with a filter, so validate the state here.
        var tracking = MatchingRows(run($"show device-tracking database{scope}"), IsModernCurrent).ToList();
        if (tracking.Count == 0)
            tracking.AddRange(MatchingRows(run($"show ip device tracking all{scope}"), IsLegacyActive));
        AddCurrent(tracking);
        AddCurrent(Matching(run($"show ip dhcp snooping binding{scope}")));

        foreach (var line in run($"show ip source binding{scope}").Split('\n'))
        {
            var fields = Regex.Split(line.Trim(), @"\s+");
            // Both static and DHCP-snooping source-guard rows use MAC, IP, lease, type, VLAN, interface.
            if (fields.Length != 6 || !fields[3].Equals("static", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(fields[4], out _)) continue;
            foreach (var binding in Matching(line))
                result.Add(new(binding.IpAddress, binding.MacAddress, switchIp, fields[5], fields[4]));
        }
        return result.Distinct().ToList();

        IEnumerable<CiscoOutputParser.IpMacBinding> Matching(string output) =>
            CiscoOutputParser.ParseIpMacBindings(output).Where(x => ip is null || x.IpAddress == ip);
        IEnumerable<CiscoOutputParser.IpMacBinding> MatchingRows(string output, Func<string, bool> current) =>
            output.Split('\n').Where(current).SelectMany(Matching);
        void AddCurrent(IEnumerable<CiscoOutputParser.IpMacBinding> rows) =>
            result.AddRange(rows.Select(row => new CiscoIpMacObservation(row.IpAddress, row.MacAddress)));
    }

    internal static CiscoIpMacResolution Resolve(IEnumerable<CiscoIpMacObservation> rows, string? localMac)
    {
        var observations = rows.ToList();
        IEnumerable<string> current = observations.Where(row => !row.IsStatic).Select(row => row.MacAddress);
        if (localMac is not null) current = current.Append(localMac);
        var mac = PortLocationPolicy.UniqueMac(current, out var conflicting);
        if (mac is not null || conflicting) return new(mac, conflicting, []);

        var hints = observations.Where(row => row.IsStatic).ToList();
        mac = PortLocationPolicy.UniqueMac(hints.Select(row => row.MacAddress), out conflicting);
        return new(mac, conflicting, hints);
    }

    private static bool IsLegacyActive(string row) =>
        Regex.IsMatch(row.TrimEnd(), @"(?i)\sACTIVE$");

    private static bool IsModernCurrent(string row) =>
        !Regex.IsMatch(row, @"(?i)^\s*[SL]\s") &&
        Regex.IsMatch(row, @"(?i)(?:^|\s)(?:REACHABLE|ACTIVE)(?=\s|$)");
}
