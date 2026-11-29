namespace CiscoTopology.Application;
public sealed record TopologyNode(string Id, string Label, string IpAddress, string Model, string Status, int VlanCount, int ActivePorts);
public sealed record TopologyEdge(string Id, string Source, string Target, string SourcePort, string TargetPort, string Protocol);
public sealed record TopologySnapshot(IReadOnlyCollection<TopologyNode> Nodes, IReadOnlyCollection<TopologyEdge> Edges, DateTimeOffset GeneratedAt);
public interface ITopologyQuery { TopologySnapshot GetCurrent(); }
public sealed class EmptyTopologyQuery : ITopologyQuery { public TopologySnapshot GetCurrent() => new([], [], DateTimeOffset.UtcNow); }
