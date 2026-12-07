using System.Text.RegularExpressions;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal static class CiscoNeighborEvidence
{
    internal static IReadOnlySet<string> Read(Func<string, string> run)
    {
        var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // CDP detail exposes local port and capabilities even without a management address.
        foreach (var block in Regex.Split(run("show cdp neighbors detail"), @"(?im)(?=^\s*Device ID:)|^\s*-{5,}\s*$"))
        {
            var local = Regex.Match(block, @"(?im)^\s*Interface:\s*([^,\r\n]+)");
            var caps = Regex.Match(block, @"(?im)\bCapabilities:[ \t]*([^\r\n]*)");
            if (local.Success && caps.Success && Regex.IsMatch(caps.Groups[1].Value, @"(?i)\b(?:Switch|Router|Bridge)\b"))
                ports.Add(PortLocationPolicy.InterfaceKey(local.Groups[1].Value));
        }

        // The summary always has a Local Intf column; some IOS detail variants omit it.
        var lldp = run("show lldp neighbors");
        if (!Regex.IsMatch(lldp, @"(?im)^[^\r\n]*\bLocal\s+Intf\s+Hold[ -]?time\s+Capabilit(?:y|ies)\s+Port\s+ID\b"))
            return ports;
        foreach (var line in lldp.Split('\n'))
        {
            var row = Regex.Match(line, @"(?:^|\s)(?<port>[A-Za-z-]+[ \t]*\d+(?:/\d+)*)[ \t]+\d+[ \t]+(?<caps>[BRSTCOWP](?:[ \t]*,[ \t]*[BRSTCOWP])*)[ \t]+\S");
            if (row.Success && row.Groups["caps"].Value.IndexOfAny(['B', 'R']) >= 0)
                ports.Add(PortLocationPolicy.InterfaceKey(row.Groups["port"].Value));
        }
        return ports;
    }
}
