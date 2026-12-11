using Microsoft.AspNetCore.SignalR;
using Orbit.Contracts.Loadout;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Routing;
using Orbit.Contracts.Workloads;

namespace Orbit.ControlPlane.Hubs;

public class SignalRRealtimeBroadcaster(IHubContext<OrbitHub> hub) : IRealtimeBroadcaster
{
    public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("NodeUpdated", node, ct);

    public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("TelemetryUpdated", sample, ct);

    public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("NodeEventLogged", nodeEvent, ct);

    public Task BroadcastDeploymentUpdatedAsync(DeploymentInstanceDto instance, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("DeploymentUpdated", instance, ct);

    public Task BroadcastRoutingStatsUpdatedAsync(RoutingSnapshotDto snapshot, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("RoutingStatsUpdated", snapshot, ct);

    public Task BroadcastExperimentProgressAsync(ExperimentProgressDto progress, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("ExperimentProgress", progress, ct);

    public Task BroadcastTrafficPulseAsync(TrafficPulseDto pulse, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("TrafficPulse", pulse, ct);
}
