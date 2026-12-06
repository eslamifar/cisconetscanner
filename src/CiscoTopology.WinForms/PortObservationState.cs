using System.Text.RegularExpressions;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

// Owned by one validated connection. All callers run on the WinForms UI thread.
internal sealed class PortObservationState
{
    private readonly Dictionary<(string Switch, string Port), (long Revision, PortObservation Observation)> _ports = [];
    public long Revision { get; private set; }
    public event Action<PortObservation>? Changed;

    public void Publish(PortSnapshot snapshot)
    {
        var observation = PortObservation.FromSnapshot(snapshot);
        _ports[Key(snapshot.SwitchIpAddress, snapshot.InterfaceName)] = (++Revision, observation);
        Changed?.Invoke(observation);
    }

    // A scan can read the device before a change but finish afterwards. Its completion time is not its freshness.
    public PortObservation? ChangedSince(string? switchAddress, string? port, long revision) =>
        _ports.TryGetValue(Key(switchAddress, port), out var entry) && entry.Revision > revision
            ? entry.Observation
            : null;

    internal static (string Switch, string Port) Key(string? switchAddress, string? port) =>
        (switchAddress?.Trim().ToUpperInvariant() ?? string.Empty, NormalizeInterface(port ?? string.Empty));

    private static string NormalizeInterface(string port)
    {
        var value = port.Trim().ToLowerInvariant();
        foreach (var (full, shortName) in new (string, string)[]
        {
            ("twentyfivegige", "twe"), ("twentyfivegigabitethernet", "twe"),
            ("hundredgigabitethernet", "hu"), ("hundredgige", "hu"),
            ("fortygigabitethernet", "fo"), ("fortygige", "fo"),
            ("tengigabitethernet", "te"), ("fivegigabitethernet", "fi"),
            ("twogigabitethernet", "tw"), ("gigabitethernet", "gi"),
            ("fastethernet", "fa"), ("port-channel", "po"), ("ethernet", "eth"), ("vlan", "vl")
        })
            if (value.StartsWith(full, StringComparison.Ordinal))
                return shortName + value[full.Length..];
        return value;
    }
}

internal enum PortLink { Unknown, Up, Down, AdministrativelyDown, ErrDisabled }

internal sealed record PortObservation(PortSnapshot Snapshot, PortLink Link, string Mode,
    string? AccessVlan, string Description, string Details)
{
    internal const string Unverified = "اتصال نیاز به تأیید دارد";
    internal const string RecheckEvidence = "وضعیت پورت تازه است؛ اتصال دستگاه دوباره تأیید نشده است.";

    public bool Matches(string? switchAddress, string? port) =>
        PortObservationState.Key(switchAddress, port) ==
        PortObservationState.Key(Snapshot.SwitchIpAddress, Snapshot.InterfaceName);

    public bool IsDown => Link is PortLink.Down or PortLink.AdministrativelyDown or PortLink.ErrDisabled;

    public string LinkLabel => Link switch
    {
        PortLink.Up => "لینک برقرار",
        PortLink.Down => "قطع",
        PortLink.AdministrativelyDown => "خاموش‌شده توسط مدیر",
        PortLink.ErrDisabled => "Err-disabled",
        _ => "نامشخص"
    };

    public NetworkScanEntry Apply(NetworkScanEntry item)
    {
        var previousDetails = item.PortDetails ?? string.Empty;
        var errdisableMarker = Regex.Match(previousDetails, @"ErrDisableRecovery=(?:Enabled|Disabled)", RegexOptions.IgnoreCase).Value;
        var portFastMarker = Regex.Match(previousDetails, @"PortFast=(?:Enabled|Disabled)", RegexOptions.IgnoreCase).Value;
        if (Regex.IsMatch(Snapshot.RunningConfig, @"(?im)^\s*(?:no\s+spanning-tree\s+portfast\b|spanning-tree\s+portfast\s+disable\b)"))
            portFastMarker = "PortFast=Disabled";
        else if (Regex.IsMatch(Snapshot.RunningConfig, @"(?im)^\s*spanning-tree\s+portfast\b"))
            portFastMarker = "PortFast=Enabled";
        var details = string.Join("; ", new[]
        {
            $"Link={LinkLabel}", Details, portFastMarker, errdisableMarker
        }.Where(value => !string.IsNullOrWhiteSpace(value)));

        // A fresh switchport snapshot confirms port state, not the current IP-to-MAC identity of the old endpoint.
        return item with
        {
            InterfaceMode = Mode,
            Vlan = item.IsPortSummary ? AccessVlan : null,
            Description = Description,
            PortDetails = details,
            Status = IsDown ? "قطع" :
                item.IsPortSummary ? LinkLabel : Unverified,
            ConfidenceLevel = item.IsPortSummary ? "نامشخص" : "آخرین مشاهده",
            Evidence = item.IsPortSummary ? LinkLabel : RecheckEvidence
        };
    }

    public ClientLocationResult Apply(ClientLocationResult result) =>
        // The configured access/native VLAN is not the client's learned VLAN, and a fresh port
        // snapshot alone does not establish that the previously identified device is still connected.
        result with
        {
            InterfaceMode = Mode,
            Vlan = string.Empty,
            IsLikelyAttachment = false,
            AttachmentConfidence = 0,
            ConfidenceLevel = "آخرین مشاهده",
            Evidence = RecheckEvidence
        };

    public static PortObservation FromSnapshot(PortSnapshot snapshot)
    {
        var expected = PortObservationState.Key(snapshot.SwitchIpAddress, snapshot.InterfaceName);
        var header = Regex.Matches(snapshot.InterfaceStatus,
            @"(?im)^\s*(?<port>\S+)\s+is\s+(?<state>administratively down|err-disabled|up|down),\s+line protocol is\s+(?<protocol>up|down)\b(?<tail>[^\r\n]*)")
            .Cast<Match>().FirstOrDefault(m => PortObservationState.Key(snapshot.SwitchIpAddress, m.Groups["port"].Value) == expected);
        var link = header switch
        {
            null => PortLink.Unknown,
            _ when header.Groups["tail"].Value.Contains("err-disabled", StringComparison.OrdinalIgnoreCase) ||
                   header.Groups["state"].Value.Equals("err-disabled", StringComparison.OrdinalIgnoreCase) => PortLink.ErrDisabled,
            _ when header.Groups["state"].Value.Equals("administratively down", StringComparison.OrdinalIgnoreCase) => PortLink.AdministrativelyDown,
            _ when header.Groups["state"].Value.Equals("up", StringComparison.OrdinalIgnoreCase) &&
                   header.Groups["protocol"].Value.Equals("up", StringComparison.OrdinalIgnoreCase) => PortLink.Up,
            _ => PortLink.Down
        };
        var operationalMode = Field(snapshot.Switchport, "Operational Mode");
        var mode = snapshot.IsTrunk ? "Trunk" :
            snapshot.SupportsSwitchport && (operationalMode.Contains("access", StringComparison.OrdinalIgnoreCase) ||
                Field(snapshot.Switchport, "Administrative Mode").Contains("access", StringComparison.OrdinalIgnoreCase))
                ? "Access" : Field(snapshot.Switchport, "Switchport").Equals("Disabled", StringComparison.OrdinalIgnoreCase) ||
                             !snapshot.SupportsSwitchport ? "Routed" : "نامشخص";
        var accessMatch = Regex.Match(Field(snapshot.Switchport, "Access Mode VLAN"), @"^\d+\b");
        var accessVlan = mode == "Access" && accessMatch.Success ? accessMatch.Value : null;
        var description = Regex.Match(snapshot.RunningConfig, @"(?im)^\s*description[ \t]+([^\r\n]+)").Groups[1].Value.Trim();
        var details = string.Join("; ", snapshot.Switchport.Split('\n').Select(x => x.Trim()).Where(line =>
            new[] { "Operational Mode:", "Access Mode VLAN:", "Trunking Native Mode VLAN:",
                "Trunking VLANs Enabled:", "Voice VLAN:" }.Any(label => line.StartsWith(label, StringComparison.OrdinalIgnoreCase))));
        return new(snapshot, link, mode, accessVlan, description, details);
    }

    private static string Field(string text, string label) =>
        Regex.Match(text, $@"(?im)^[ \t]*{Regex.Escape(label)}:[ \t]*([^\r\n]*)").Groups[1].Value.Trim();
}
