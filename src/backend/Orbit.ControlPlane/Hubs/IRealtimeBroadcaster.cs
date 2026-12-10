using Orbit.Contracts.Nodes;

namespace Orbit.ControlPlane.Hubs;

public interface IRealtimeBroadcaster
{
    Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default);
    Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default);
    Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default);
}
