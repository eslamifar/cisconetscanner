namespace CiscoTopology.Application;

public sealed record DiscoveryCredential(string Username, string Password, string? EnablePassword);
public sealed record StartDiscoveryCommand(string Name, string IpAddress, int Port, string Username, string Password, string? EnablePassword, int MaxDepth, string DiscoveryProtocol, IReadOnlyCollection<DiscoveryCredential>? AdditionalCredentials = null)
{
    public IReadOnlyCollection<DiscoveryCredential> Credentials =>
        [new(Username, Password, EnablePassword), .. AdditionalCredentials ?? []];
}
public sealed record CiscoVlanResult(int Id, string Name, string Status);
public sealed record CiscoInterfaceResult(string Name, string IpAddress, string Status, string Protocol, string? Description, string SwitchportMode, int? AccessVlan, int? NativeVlan, string? AllowedVlans);
public sealed record CiscoDeviceResult(string Hostname, string ManagementIp, string? Model, string? SerialNumber, string? OsVersion, string? Uptime, int InterfaceCount, int ActiveInterfaceCount, IReadOnlyCollection<CiscoInterfaceResult> Interfaces, IReadOnlyCollection<CiscoVlanResult> Vlans, string Status, string? ErrorMessage);
public sealed record CiscoLinkResult(string SourceDevice, string SourceIp, string SourcePort, string TargetDevice, string? TargetIp, string TargetPort, string Protocol);
public sealed record CiscoNetworkResult(IReadOnlyCollection<CiscoDeviceResult> Devices, IReadOnlyCollection<CiscoLinkResult> Links, int DiscoveredCount, int FailedCount);
public sealed record DiscoveryJobResult(Guid JobId, Guid OperationId, int Revision, string Name, string Status, string Stage, string IpAddress, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, CiscoDeviceResult? Device, CiscoNetworkResult? Network, string? ErrorCode, string? ErrorMessage);
public sealed record DiscoveryJobSummary(Guid JobId, Guid OperationId, int Revision, int RevisionCount, string Name, string Status, string Stage, string IpAddress, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, int DiscoveredCount, int FailedCount);

public interface IDiscoveryJobService
{
    DiscoveryJobResult Start(StartDiscoveryCommand command);
    DiscoveryJobResult? Get(Guid jobId);
    IReadOnlyCollection<DiscoveryJobSummary> List();
    DiscoveryJobResult? Rename(Guid jobId, string name);
    bool Delete(Guid jobId);
    DiscoveryJobResult? Rerun(Guid jobId);
    IReadOnlyCollection<DiscoveryJobSummary> Revisions(Guid jobId);
}
