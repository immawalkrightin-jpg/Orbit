namespace Orbit.Domain.Nodes;

public enum NodeStatus { Online, Degraded, Offline }
public enum NodeEventType { Registered, Reconnected, Degraded, Offline, Disconnected, CapabilitiesUpdated }

public class WorkerNode
{
    public required string NodeId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Region { get; set; } = "";
    public int TotalCpuCores { get; set; }
    public long TotalRamMb { get; set; }
    public NodeStatus Status { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; }
    public double? LastRttMs { get; set; }
    public double? LatestCpuPercent { get; set; }
    public long? LatestUsedRamMb { get; set; }
    public DateTimeOffset RegisteredAtUtc { get; set; }
    public List<NodeCapability> Capabilities { get; set; } = [];
}
public class NodeCapability
{
    public long Id { get; set; }
    public required string NodeId { get; set; }
    public required string Key { get; set; }
    public required string Value { get; set; }
    public bool IsSimulated { get; set; }
}
public class NodeTelemetrySnapshot
{
    public long Id { get; set; }
    public required string NodeId { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
    public double CpuUsagePercent { get; set; }
    public long UsedRamMb { get; set; }
    public long AvailableRamMb { get; set; }
    public double? RttMs { get; set; }
}
public class NodeEvent
{
    public long Id { get; set; }
    public required string NodeId { get; set; }
    public NodeEventType EventType { get; set; }
    public string Message { get; set; } = "";
    public DateTimeOffset OccurredAtUtc { get; set; }
}
