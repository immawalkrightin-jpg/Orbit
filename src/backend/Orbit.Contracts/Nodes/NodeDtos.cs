using Orbit.Contracts.Protocol;
namespace Orbit.Contracts.Nodes;

public record NodeSummaryDto(string NodeId, string DisplayName, string Hostname, string Region, string Status, int TotalCpuCores, long TotalRamMb,
    DateTimeOffset LastSeenUtc, double? LastRttMs, double? LatestCpuPercent, long? LatestUsedRamMb, List<CapabilityDto> Capabilities);
public record TelemetrySampleDto(string NodeId, DateTimeOffset CapturedAtUtc, double CpuUsagePercent, long UsedRamMb, long AvailableRamMb, double? RttMs);
public record NodeDetailDto(NodeSummaryDto Summary, DateTimeOffset RegisteredAtUtc, TelemetrySampleDto? LatestTelemetry);
public record NodeEventDto(long Id, string NodeId, string EventType, string Message, DateTimeOffset OccurredAtUtc);
public record ClusterSnapshotDto(List<NodeSummaryDto> Nodes, List<NodeEventDto> RecentEvents);
public record SystemCapabilitiesDto(string Stage, Dictionary<string, bool> Features);
