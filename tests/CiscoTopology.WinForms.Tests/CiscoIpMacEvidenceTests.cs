using CiscoTopology.Infrastructure.ClientLocation;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class CiscoIpMacEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsOnlyActiveLegacyRowsForTargetedAndBulkLookups(bool targeted)
    {
        const string ip = "192.0.2.10";
        const string output = """
            IP Address    MAC Address    Vlan  Interface           STATE
            192.0.2.10    0001.2222.3333  10   GigabitEthernet1/0/1 INACTIVE
            192.0.2.10    0004.5555.6666  20   GigabitEthernet1/0/2 ACTIVE
            192.0.2.100   0007.8888.9999  30   GigabitEthernet1/0/3 ACTIVE
            """;
        var rows = CiscoIpMacEvidence.Read("192.0.2.2", targeted ? ip : null, cmd => cmd switch
        {
            "show device-tracking database" or "show device-tracking database | include 192.0.2.10" => "% Invalid input",
            "show ip device tracking all" or "show ip device tracking all | include 192.0.2.10" => output,
            _ => ""
        });

        Assert.Equal(targeted ? 1 : 2, rows.Count);
        var resolution = CiscoIpMacEvidence.Resolve(rows.Where(r => r.IpAddress == ip), null);
        Assert.Equal("000455556666", resolution.MacAddress);
        Assert.False(resolution.Conflicting);
    }

    [Fact]
    public void CurrentModernRowsCanHaveTimeLeftAfterStateAndStillConflict()
    {
        var rows = CiscoIpMacEvidence.Read("192.0.2.2", null, cmd => cmd switch
        {
            "show device-tracking database" => """
                ARP 192.0.2.10 0004.5555.6666 Gi1/0/2 20 0005 4s REACHABLE 241 s
                ARP 192.0.2.10 0007.8888.9999 Gi1/0/3 20 0005 7m STALE 1 s
                """,
            "show ip arp" => "Internet 192.0.2.10 0 0001.2222.3333 ARPA Vlan20",
            _ => ""
        });

        Assert.Equal(2, rows.Count);
        Assert.True(CiscoIpMacEvidence.Resolve(rows, null).Conflicting);
    }

    [Fact]
    public void StaticOnlyIsAHintThatMustMatchLiveSwitchPortAndVlan()
    {
        var rows = CiscoIpMacEvidence.Read("192.0.2.2", "192.0.2.10", cmd =>
            cmd.StartsWith("show ip source binding", StringComparison.Ordinal)
                ? "0004.5555.6666 192.0.2.10 infinite static 20 GigabitEthernet1/0/2"
                : "");
        var resolution = CiscoIpMacEvidence.Resolve(rows, null);
        Assert.Equal("000455556666", resolution.MacAddress);
        Assert.False(resolution.Corroborates("192.0.2.3", "Gi1/0/2", "20"));
        Assert.False(resolution.Corroborates("192.0.2.2", "Gi1/0/3", "20"));
        Assert.False(resolution.Corroborates("192.0.2.2", "Gi1/0/2", "21"));
        Assert.True(resolution.Corroborates("192.0.2.2", "Gi1/0/2", "20"));

        var reassigned = CiscoIpMacEvidence.Resolve(rows, "0001.2222.3333");
        Assert.Equal("000122223333", reassigned.MacAddress);
        Assert.Empty(reassigned.StaticHints);
    }
}
