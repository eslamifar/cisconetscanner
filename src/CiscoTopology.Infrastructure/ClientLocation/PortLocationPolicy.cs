using System.Text.RegularExpressions;
using CiscoTopology.Application;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal enum PortLocationState { Unknown, Verified, LastSeen, Ambiguous }

internal readonly record struct PortEvidence(
    string SwitchIp, string InterfaceName, string Vlan, string Mode,
    bool IsLive, bool IsConnected, bool IsInfrastructure);

internal readonly record struct PortDecision<T>(PortLocationState State, T? Candidate, string Reason)
    where T : class;

internal static class PortLocationPolicy
{
    internal const string ConflictingBindings = "نگاشت IP به MAC متناقض است";
    internal const string Insufficient = "شواهد پورت کافی نیست";

    internal static string Label(PortLocationState state) => state switch
    {
        PortLocationState.Verified => "تأییدشده",
        PortLocationState.LastSeen => "آخرین مشاهده",
        PortLocationState.Ambiguous => "مبهم",
        _ => "نامشخص"
    };

    internal static PortDecision<T> Decide<T>(IEnumerable<T> rows, Func<T, PortEvidence> describe, bool complete)
        where T : class
    {
        var candidates = rows.Select(row => (Row: row, Evidence: describe(row)))
            .Where(x => !x.Evidence.IsInfrastructure && IsAccess(x.Evidence.Mode))
            .GroupBy(x => (x.Evidence.SwitchIp.Trim().ToLowerInvariant(),
                InterfaceKey(x.Evidence.InterfaceName), x.Evidence.Vlan))
            .Select(g => g.OrderByDescending(x => x.Evidence.IsLive && x.Evidence.IsConnected)
                .ThenByDescending(x => x.Evidence.IsLive).First()).ToList();
        var live = candidates.Where(x => x.Evidence.IsLive && x.Evidence.IsConnected).ToList();
        if (live.Count > 1)
            return new(PortLocationState.Ambiguous, null, "چند پورت محتمل پیدا شد");
        if (live.Count == 1)
            return complete
                ? new(PortLocationState.Verified, live[0].Row, "مشاهدهٔ زنده روی پورت دسترسی")
                : new(PortLocationState.Ambiguous, null, "پوشش اسکن ناقص است");

        var historical = candidates.Where(x => !x.Evidence.IsLive).ToList();
        if (historical.Count > 1)
            return new(PortLocationState.Ambiguous, null, "چند پورت محتمل پیدا شد");
        if (historical.Count == 1)
            return new(PortLocationState.LastSeen, historical[0].Row, Label(PortLocationState.LastSeen));
        return new(PortLocationState.Unknown, null, Insufficient);
    }

    internal static string? UniqueMac(IEnumerable<string> observations, out bool conflicting)
    {
        var matches = observations
            .Select(x => CiscoOutputParser.TryNormalizeTarget(x, out _, out var mac) ? mac : null)
            .OfType<string>()
            .Where(mac => mac is not ("000000000000" or "FFFFFFFFFFFF"))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        conflicting = matches.Count > 1;
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static bool IsPath(string switchIp, string port, string mode, IReadOnlyCollection<DiscoveredCiscoLink>? links,
        IReadOnlySet<string>? neighborPorts = null)
    {
        var key = InterfaceKey(port);
        if (neighborPorts?.Contains(key) == true || key.StartsWith("po", StringComparison.Ordinal) ||
            mode.Contains("trunk", StringComparison.OrdinalIgnoreCase))
            return true;
        return links?.Any(link =>
            (SameSwitch(link.SourceIpAddress) && (Matches(link.SourceInterface) || Matches(link.SourceAggregateInterface))) ||
            (SameSwitch(link.TargetIpAddress) && (Matches(link.TargetInterface) || Matches(link.TargetAggregateInterface)))) == true;

        bool SameSwitch(string value) => value.Equals(switchIp, StringComparison.OrdinalIgnoreCase);
        bool Matches(string? value) => !string.IsNullOrWhiteSpace(value) && InterfaceKey(value) == key;
    }

    internal static string InventoryMode(string? details)
    {
        var mode = Regex.Match(details ?? "", @"(?:^|;\s*)Operational Mode:\s*([^;]+)",
            RegexOptions.IgnoreCase).Groups[1].Value;
        if (mode.Contains("trunk", StringComparison.OrdinalIgnoreCase)) return "Trunk";
        return IsAccess(mode) ? "Access" : "unknown";
    }

    internal static bool IsAccess(string mode) => mode.Contains("access", StringComparison.OrdinalIgnoreCase) &&
        !mode.Contains("trunk", StringComparison.OrdinalIgnoreCase);

    internal static string InterfaceKey(string value) => Regex.Replace(value.Trim(), @"[ \t]+(?=\d)", "")
        .Replace("TwentyFiveGigE", "Twe", StringComparison.OrdinalIgnoreCase)
        .Replace("TwentyFiveGigabitEthernet", "Twe", StringComparison.OrdinalIgnoreCase)
        .Replace("FortyGigabitEthernet", "Fo", StringComparison.OrdinalIgnoreCase)
        .Replace("HundredGigabitEthernet", "Hu", StringComparison.OrdinalIgnoreCase)
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("Gig", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase)
        .Replace("Ethernet", "Eth", StringComparison.OrdinalIgnoreCase)
        .ToLowerInvariant();
}
