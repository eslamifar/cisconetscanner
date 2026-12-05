using CiscoTopology.Application;
using CiscoTopology.WinForms;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class AuditRuleEngineTests
{
    [Fact]
    public void OrRule_MatchesWhenOneProtectionIsMissing()
    {
        var entry = Entry("Access", "PortFast=Enabled; ErrDisableRecovery=Disabled", "Office");
        var rule = new AuditRule("Protection", "Access", true, true, false, false);
        Assert.True(AuditRuleEngine.Matches(entry, rule));
    }

    [Fact]
    public void AndRule_RequiresAllSelectedProblems()
    {
        var entry = Entry("Access", "PortFast=Enabled; ErrDisableRecovery=Disabled", "Office");
        var rule = new AuditRule("Protection", "Access", true, true, false, true);
        Assert.False(AuditRuleEngine.Matches(entry, rule));
    }

    [Fact]
    public void PortType_IsAppliedBeforeConditions()
    {
        var entry = Entry("Trunk", "PortFast=Disabled; ErrDisableRecovery=Disabled", null);
        var rule = new AuditRule("Access only", "Access", true, true, true, false);
        Assert.False(AuditRuleEngine.Matches(entry, rule));
    }

    [Fact]
    public void MissingDescription_CanBeAudited()
    {
        var entry = Entry("Access", "PortFast=Enabled; ErrDisableRecovery=Enabled", "  ");
        var rule = new AuditRule("Description", "Any", false, false, true, false);
        Assert.True(AuditRuleEngine.Matches(entry, rule));
    }

    private static NetworkScanEntry Entry(string mode, string details, string? description) => new(
        "PC", "192.0.2.10", "0011.2233.4455", "10", mode, "Gi1/0/1", "192.0.2.1", "SW1",
        "High", "test", "Active", DateTimeOffset.UtcNow, description, details);
}
