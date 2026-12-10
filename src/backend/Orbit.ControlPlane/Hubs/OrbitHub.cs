using Microsoft.AspNetCore.SignalR;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Contracts.Nodes;
using Orbit.Domain.Nodes;

namespace Orbit.ControlPlane.Hubs;

public class OrbitHub(INodeRepository repo) : Hub
{
    public async Task<ClusterSnapshotDto> GetClusterSnapshot()
    {
        var ct = Context.ConnectionAborted;
        var nodes = await repo.GetAllNodesAsync(ct);
        var events = await repo.GetRecentEventsAsync(50, ct);
        return new ClusterSnapshotDto(
            nodes.Select(NodeMapper.ToSummary).ToList(),
            events.Select(NodeMapper.ToEventDto).ToList());
    }
}
