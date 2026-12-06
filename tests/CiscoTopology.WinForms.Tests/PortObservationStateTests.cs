using CiscoTopology.Application;
using CiscoTopology.WinForms;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class PortObservationStateTests
{
    private const string Switch = "192.168.10.1";
    private const string Interface = "GigabitEthernet1/0/4";
    private const string Alias = "Gi1/0/4";

    [Fact]
    public void ScanStartedBeforeShutdown_UsesNewestSnapshotOnlyForTheMatchingPort()
    {
        var state = new PortObservationState();
        var notices = new List<PortObservation>();
        state.Changed += notices.Add;
        var beforeScan = state.Revision;
        state.Publish(Snapshot("Gi1/0/4 is up, line protocol is up (connected)"));
        state.Publish(Snapshot("GigabitEthernet1/0/4 is administratively down, line protocol is down (disabled)"));

        Assert.Equal(2, notices.Count);
        Assert.Same(notices[1], state.ChangedSince(Switch, Alias, beforeScan));
        Assert.Equal(PortLink.AdministrativelyDown, notices[1].Link);
        Assert.Null(state.ChangedSince("192.168.10.2", Alias, beforeScan));
        Assert.Null(state.ChangedSince(Switch, "Gi1/0/14", beforeScan));
        Assert.Null(state.ChangedSince(Switch, Alias, state.Revision));
    }

    [Fact]
    public void ShutdownUpdatesBothViewsWithoutClaimingTheEndpointOrItsOldVlan()
    {
        var observation = PortObservation.FromSnapshot(Snapshot("Gi1/0/4 is down, line protocol is down (err-disabled)"));
        var entry = new NetworkScanEntry("Old endpoint", "192.168.10.22", "0011.2233.4455", "20", "Access",
            Alias, Switch, "Access01", "تأییدشده", "MAC table", "فعال", DateTimeOffset.UtcNow);
        var search = new ClientLocationResult("Access01", Switch, Alias, "20", "0011.2233.4455", "192.168.10.22",
            "Access", true, 180, "تأییدشده", "MAC table");

        var updatedScan = observation.Apply(entry);
        var updatedSearch = observation.Apply(search);

        Assert.Equal(PortLink.ErrDisabled, observation.Link);
        Assert.Equal("قطع", updatedScan.Status);
        Assert.Equal("Printer", updatedScan.Description);
        Assert.Null(updatedScan.Vlan);
        Assert.Equal("30", observation.Apply(entry with { IsPortSummary = true }).Vlan);
        Assert.False(updatedSearch.IsLikelyAttachment);
        Assert.Empty(updatedSearch.Vlan);
        Assert.Equal(updatedSearch.ConfidenceLevel, updatedScan.ConfidenceLevel);
        Assert.Equal(updatedSearch.Evidence, updatedScan.Evidence);
    }

    [Theory]
    [InlineData("Gi1/0/4 is up, line protocol is up (connected)", true)]
    [InlineData("Gi1/0/14 is up, line protocol is up (connected)", false)]
    [InlineData("Command unavailable: timeout", false)]
    public void LinkUpOrUnavailable_DoesNotReconfirmAnOldEndpoint(string output, bool linkUp)
    {
        var observation = PortObservation.FromSnapshot(Snapshot(output));
        var entry = new NetworkScanEntry("Old endpoint", "192.168.10.22", "0011.2233.4455", "20", "Access",
            Alias, Switch, "Access01", "تأییدشده", "MAC table", "فعال", DateTimeOffset.UtcNow);

        Assert.Equal(linkUp ? PortLink.Up : PortLink.Unknown, observation.Link);
        Assert.Equal(PortObservation.Unverified, observation.Apply(entry).Status);
    }

    private static PortSnapshot Snapshot(string status) =>
        new(SwitchIpAddress: Switch, SwitchName: "Access01", InterfaceName: Interface,
            Hostname: "Access01", ModelAndIos: "", Manufacturer: "Cisco",
            InterfaceStatus: status, RunningConfig: "interface Gi1/0/4\r\n description Printer\r\n",
            Switchport: "Administrative Mode: static access\r\nOperational Mode: down\r\nAccess Mode VLAN: 30 (Staff)\r\n",
            MacTable: "", Cdp: "", Lldp: "", PowerInline: "", CounterErrors: "", SpanningTree: "",
            PortSecurity: "", Logs: "", EtherChannel: "", ConnectedMacCount: 0,
            SupportsSwitchport: true, SupportsPoe: false, SupportsCableDiagnostics: false, IsTrunk: false,
            IsEtherChannelMember: false, IsManagementSensitive: false);
}
