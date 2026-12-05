using CiscoTopology.Infrastructure.ClientLocation;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class CiscoOutputParserTests
{
    [Theory]
    [InlineData("0011.2233.4455", "001122334455")]
    [InlineData("00:11:22:33:44:55", "001122334455")]
    [InlineData("00-11-22-33-44-55", "001122334455")]
    public void NormalizeTarget_AcceptsCommonMacFormats(string input, string expected)
    {
        Assert.True(CiscoOutputParser.TryNormalizeTarget(input, out _, out var mac));
        Assert.Equal(expected, mac);
    }

    [Fact]
    public void ParseCdpNeighbors_ReadsBothLinkEnds()
    {
        const string output = "-------------------------\nDevice ID: SW2\nIP address: 192.0.2.2\nInterface: GigabitEthernet1/0/1,  Port ID (outgoing port): GigabitEthernet1/0/24\n";
        var link = Assert.Single(CiscoOutputParser.ParseCdpNeighbors(output));
        Assert.Equal("192.0.2.2", link.IpAddress);
        Assert.Equal("GigabitEthernet1/0/1", link.LocalInterface);
        Assert.Equal("GigabitEthernet1/0/24", link.RemoteInterface);
    }

    [Fact]
    public void ParseEtherChannelSummary_CollectsPhysicalMembers()
    {
        const string output = "1 Po1(SU) LACP Gi1/0/1(P) Gi1/0/2(P)";
        var bundle = Assert.Single(CiscoOutputParser.ParseEtherChannelSummary(output));
        Assert.Equal("Po1", bundle.Name);
        Assert.Equal(new[] { "Gi1/0/1", "Gi1/0/2" }, bundle.Members);
    }

    [Fact]
    public void ParseAllMacTable_IgnoresCpuRows()
    {
        const string output = "10 0011.2233.4455 DYNAMIC Gi1/0/2\n1 aabb.ccdd.eeff STATIC CPU";
        var entry = Assert.Single(CiscoOutputParser.ParseAllMacTable(output));
        Assert.Equal("001122334455", entry.MacAddress);
        Assert.Equal("Gi1/0/2", entry.InterfaceName);
    }
}
