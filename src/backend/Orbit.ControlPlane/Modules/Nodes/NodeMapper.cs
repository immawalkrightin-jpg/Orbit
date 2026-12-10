using Orbit.Contracts.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.Domain.Nodes;

namespace Orbit.ControlPlane.Modules.Nodes;

public static class NodeMapper
{
    public static NodeSummaryDto ToSummary(WorkerNode n) => new(
        n.NodeId, n.DisplayName, n.Hostname, n.Region, n.Status.ToString(), n.TotalCpuCores, n.TotalRamMb,
        n.LastSeenUtc, n.LastRttMs, n.LatestCpuPercent, n.LatestUsedRamMb,
        n.Capabilities.OrderBy(c => c.Key).Select(c => new CapabilityDto(c.Key, c.Value, c.IsSimulated)).ToList());

    public static TelemetrySampleDto ToSample(NodeTelemetrySnapshot t) => new(
        t.NodeId, t.CapturedAtUtc, t.CpuUsagePercent, t.UsedRamMb, t.AvailableRamMb, t.RttMs);

    public static NodeEventDto ToEventDto(NodeEvent e) => new(
        e.Id, e.NodeId, e.EventType.ToString(), e.Message, e.OccurredAtUtc);
}
