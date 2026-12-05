using CiscoTopology.Application;
using CiscoTopology.WinForms;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class OperationalFeatureTests
{
    public OperationalFeatureTests() => LocalizationManager.Initialize();

    [Fact]
    public void PasscodeHasher_VerifiesCorrectValueAndRejectsWrongValue()
    {
        var stored = PasscodeHasher.Create("2468-safe");
        Assert.True(PasscodeHasher.Verify("2468-safe", stored));
        Assert.False(PasscodeHasher.Verify("2468-unsafe", stored));
        Assert.NotEqual("2468-safe", stored.Hash);
    }

    [Fact]
    public void RemediationPlan_AddsOnlyMissingCommandsAndRollback()
    {
        var snapshot = Snapshot(runningConfig: "interface Gi1/0/1\n spanning-tree portfast");
        var plan = PortRemediationPlanner.Create(snapshot, new(true, true, true, true, true));
        Assert.Equal(["spanning-tree bpduguard enable"], plan.Commands);
        Assert.Equal(["no spanning-tree bpduguard enable"], plan.RollbackCommands);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void RiskAssessment_BlocksSensitiveInfrastructure(bool management, bool trunk,
        bool etherChannel, bool knownUplink)
    {
        var risk = PortRiskAssessment.Evaluate(Snapshot(management: management, trunk: trunk,
            etherChannel: etherChannel), knownUplink);
        Assert.True(risk.Blocked);
        Assert.NotEmpty(risk.Reasons);
    }

    [Fact]
    public void SnapshotStore_ReportsAddedUpdatedAndRemovedEntries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "CiscoTopologyTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "snapshot.json");
        try
        {
            var store = new ScanSnapshotStore(path);
            var first = new[] { Entry("0011.2233.4455", "10", "Gi1/0/1"), Entry("aabb.ccdd.eeff", "20", "Gi1/0/2") };
            Assert.Equal(2, store.CompareAndSave(first).Count(x => x.Kind == "Added"));
            var second = new[] { Entry("0011.2233.4455", "30", "Gi1/0/3"), Entry("1122.3344.5566", "40", "Gi1/0/4") };
            var changes = store.CompareAndSave(second);
            Assert.Contains(changes, x => x.Kind == "Updated" && x.Identity == "0011.2233.4455");
            Assert.Contains(changes, x => x.Kind == "Removed" && x.Identity == "aabb.ccdd.eeff");
            Assert.Contains(changes, x => x.Kind == "Added" && x.Identity == "1122.3344.5566");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static NetworkScanEntry Entry(string mac, string vlan, string port) => new(
        "PC", "192.0.2.10", mac, vlan, "Access", port, "192.0.2.1", "SW1", "High", "test",
        "Active", DateTimeOffset.UtcNow, "Desk", "PortFast=Enabled; ErrDisableRecovery=Enabled");

    private static PortSnapshot Snapshot(string runningConfig = "interface Gi1/0/1", bool management = false,
        bool trunk = false, bool etherChannel = false) => new(
        SwitchIpAddress: "192.0.2.1", SwitchName: "SW1", InterfaceName: "Gi1/0/1", Hostname: "SW1",
        ModelAndIos: "C9300", Manufacturer: "Cisco", InterfaceStatus: "up", RunningConfig: runningConfig,
        Switchport: "Operational Mode: static access", MacTable: "", Cdp: "", Lldp: "", PowerInline: "",
        CounterErrors: "", SpanningTree: "", PortSecurity: "", Logs: "", EtherChannel: "",
        ConnectedMacCount: 1, SupportsSwitchport: true, SupportsPoe: true, SupportsCableDiagnostics: true,
        IsTrunk: trunk, IsEtherChannelMember: etherChannel, IsManagementSensitive: management,
        DefinedVlans: [1, 10, 20]);
}
