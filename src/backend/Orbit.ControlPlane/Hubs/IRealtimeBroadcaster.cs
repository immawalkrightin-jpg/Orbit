using Orbit.Contracts.Loadout;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Routing;
using Orbit.Contracts.Workloads;

namespace Orbit.ControlPlane.Hubs;

public interface IRealtimeBroadcaster
{
    Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default);
    Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default);
    Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default);

    Task BroadcastDeploymentUpdatedAsync(DeploymentInstanceDto instance, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task BroadcastRoutingStatsUpdatedAsync(RoutingSnapshotDto snapshot, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task BroadcastExperimentProgressAsync(ExperimentProgressDto progress, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task BroadcastTrafficPulseAsync(TrafficPulseDto pulse, CancellationToken ct = default) =>
        Task.CompletedTask;
}
