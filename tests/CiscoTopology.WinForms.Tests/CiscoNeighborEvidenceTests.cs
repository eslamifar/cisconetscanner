using CiscoTopology.Infrastructure.ClientLocation;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class CiscoNeighborEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AccessPortWithDownstreamNeighborIsNotAnEndpointEvenWithoutKnownLinks(bool cdp)
    {
        const string cdpDetail = """
            Device ID: downstream
            Entry address(es):
            Platform: cisco WS-C3750X, Capabilities: Switch IGMP
            Interface: GigabitEthernet1/0/40, Port ID (outgoing port): GigabitEthernet1/0/1
            """;
        const string lldpSummary = """
            Device ID           Local Intf     Hold-time  Capability      Port ID
            downstream          Gig 1/0/40     120        R, B            Gi1/0/1
            """;
        var queries = new List<string>();
        var freshPaths = CiscoNeighborEvidence.Read(query =>
        {
            queries.Add(query);
            return query switch
            {
                "show cdp neighbors detail" when cdp => cdpDetail,
                "show lldp neighbors" when !cdp => lldpSummary,
                _ => "% Invalid input detected at '^' marker."
            };
        });

        Assert.Equal(new[] { "show cdp neighbors detail", "show lldp neighbors" }, queries);
        Assert.True(IsPath("Gi1/0/40", freshPaths));
        Assert.False(IsPath("Gi1/0/1", freshPaths)); // The remote port is not a local link.
        Assert.Equal(PortLocationState.Unknown, Decide("Gi1/0/40", freshPaths));
    }

    [Fact]
    public void ARealEndpointStillQualifiesWhenNeighborDiscoveryIsDisabled()
    {
        var freshPaths = CiscoNeighborEvidence.Read(_ => "% Protocol is not enabled");
        Assert.Empty(freshPaths);
        Assert.Equal(PortLocationState.Verified, Decide("Gi1/0/40", freshPaths));
    }

    [Fact]
    public void DoesNotAttributeInfrastructureCapabilitiesToAdjacentRecordsOrStationOnlyDevices()
    {
        var freshPaths = CiscoNeighborEvidence.Read(query => query == "show cdp neighbors detail"
            ? """
              Device ID: router
              Platform: cisco, Capabilities: Router
              -------------------------
              Device ID: workstation
              Platform: endpoint, Capabilities: Host
              Interface: GigabitEthernet1/0/2, Port ID (outgoing port): eth0
              """
            : """
              Device ID           Local Intf     Hold-time  Capability      Port ID
              workstation         Gi1/0/3        120        S               eth0
              phone               Gi1/0/4        120        T               eth0
              """);

        Assert.Empty(freshPaths);
    }

    private static bool IsPath(string port, IReadOnlySet<string> freshPaths) =>
        PortLocationPolicy.IsPath("192.0.2.1", port, "Access", [], freshPaths);

    private static PortLocationState Decide(string port, IReadOnlySet<string> freshPaths) =>
        PortLocationPolicy.Decide(new[] { port }, candidate =>
            new("192.0.2.1", candidate, "40", "Access", true, true, IsPath(candidate, freshPaths)), true).State;
}
