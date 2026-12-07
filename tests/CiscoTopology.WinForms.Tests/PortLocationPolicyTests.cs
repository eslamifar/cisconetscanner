using CiscoTopology.Application;
using CiscoTopology.Infrastructure.ClientLocation;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class PortLocationPolicyTests
{
    [Fact]
    public void ReassignedIpUsesCurrentBindingAndRejectsConflictingSources()
    {
        const string output = """
            Internet  192.0.2.100  0  0011.2233.4455  ARPA  Vlan10
            Internet  192.0.2.10   0  aabb.ccdd.eeff  ARPA  Vlan10
            """;

        Assert.Equal("AABBCCDDEEFF", CiscoOutputParser.ParseArpMac(output, "192.0.2.10"));
        Assert.Null(CiscoOutputParser.ParseArpMac(output, "192.0.2.1"));
        Assert.Equal("AABBCCDDEEFF", PortLocationPolicy.UniqueMac(["aabb.ccdd.eeff", "AA-BB-CC-DD-EE-FF"], out var conflicting));
        Assert.False(conflicting);
        Assert.Null(PortLocationPolicy.UniqueMac(["aabb.ccdd.eeff", "0011.2233.4455"], out conflicting));
        Assert.True(conflicting);
    }

    [Fact]
    public void MovedClientChoosesLiveAccessNotOldPortOrPortChannel()
    {
        var old = new Observation(new("192.0.2.1", "Gi1/0/1", "20", "Access", false, false, false));
        var current = new Observation(new("192.0.2.2", "Gi1/0/2", "20", "Access", true, true, false));
        var uplink = new Observation(new("192.0.2.3", "Po1", "20", "Trunk", true, true, true));

        Assert.Equal(PortLocationState.Verified, Decide(true, old, uplink, current).State);
        Assert.Same(current, Decide(true, old, uplink, current).Candidate);
        Assert.Equal(PortLocationState.LastSeen, Decide(false, old, uplink).State);
        Assert.Equal(PortLocationState.Ambiguous, Decide(false, current, old).State);
        Assert.Null(Decide(false, current, old).Candidate);
    }

    [Fact]
    public void SimultaneousAccessCandidatesDoNotSilentlyChooseOne()
    {
        var a = new Observation(new("192.0.2.1", "Gi1/0/1", "10", "Access", true, true, false));
        var duplicate = new Observation(a.Evidence with { InterfaceName = "GigabitEthernet1/0/1" });
        var b = new Observation(a.Evidence with { InterfaceName = "Gi1/0/2" });

        Assert.Equal(PortLocationState.Verified, Decide(true, a, duplicate).State);
        Assert.Equal(PortLocationState.Ambiguous, Decide(true, a, b).State);
        Assert.Null(Decide(true, a, b).Candidate);
        Assert.Equal(PortLocationState.Unknown, Decide(true, new Observation(a.Evidence with { IsConnected = false })).State);
        Assert.Equal(PortLocationState.Unknown, Decide(true, new Observation(a.Evidence with { Mode = "unknown" })).State);
    }

    [Fact]
    public void RecognizesBothEndsOfAnUplinkAndAnEmptyMacTable()
    {
        DiscoveredCiscoLink[] links = [new("192.0.2.1", "GigabitEthernet1/0/48",
            "192.0.2.2", "TenGigabitEthernet1/1/1", "Po1", "Port-channel2")];
        Assert.True(PortLocationPolicy.IsPath("192.0.2.2", "Te1/1/1", "unknown", links));
        Assert.True(PortLocationPolicy.IsPath("192.0.2.2", "Po2", "unknown", links));
        Assert.False(PortLocationPolicy.IsPath("192.0.2.2", "Gi1/0/1", "Access", links));
        Assert.True(CiscoOutputParser.IsMacTableOutput("Vlan    Mac Address       Type        Ports\r\n----    -----------       --------    -----\r\n"));
        Assert.False(CiscoOutputParser.IsMacTableOutput("% Invalid input detected at '^' marker."));
    }

    private static PortDecision<Observation> Decide(bool complete, params Observation[] observations) =>
        PortLocationPolicy.Decide(observations, x => x.Evidence, complete);

    private sealed record Observation(PortEvidence Evidence);
}
