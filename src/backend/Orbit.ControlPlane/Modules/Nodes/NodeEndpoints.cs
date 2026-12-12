using Orbit.Contracts.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.ControlPlane.Hubs;
using Orbit.Domain.Nodes;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Nodes;

public record UpdateNodeCapabilitiesRequest(List<CapabilityDto> Capabilities);

public static class NodeEndpoints
{
    private const string Stage = "v0.5.5-profiler";

    public static void MapNodeEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", async (OrbitDbContext db, CancellationToken ct) =>
        {
            var up = await db.Database.CanConnectAsync(ct);
            var body = new
            {
                status = up ? "Healthy" : "Unhealthy",
                database = up ? "Connected" : "Disconnected",
                utcTime = DateTimeOffset.UtcNow,
                stage = Stage
            };
            return Results.Json(body, statusCode: up ? 200 : 503);
        });

        api.MapGet("/system/capabilities", () => new SystemCapabilitiesDto(Stage, new()
        {
            ["infrastructure"] = true, ["workloads"] = true, ["routing"] = true,
            ["loadout"] = true, ["digitalTwin"] = true, ["mlops"] = false
        }));

        api.MapGet("/nodes", async (INodeRepository repo, CancellationToken ct) =>
            (await repo.GetAllNodesAsync(ct)).Select(NodeMapper.ToSummary).ToList());

        api.MapGet("/nodes/events", async (INodeRepository repo, CancellationToken ct, int limit = 50) =>
            (await repo.GetRecentEventsAsync(Math.Clamp(limit, 1, 200), ct))
                .Select(NodeMapper.ToEventDto)
                .ToList());

        api.MapGet("/nodes/{nodeId}", async (string nodeId, INodeRepository repo, CancellationToken ct) =>
        {
            var found = await repo.GetNodeWithLatestTelemetryAsync(nodeId, ct);
            if (found is null) return Results.NotFound();
            var (node, latest) = found.Value;
            return Results.Ok(new NodeDetailDto(NodeMapper.ToSummary(node), node.RegisteredAtUtc,
                latest is null ? null : NodeMapper.ToSample(latest)));
        });

        api.MapGet("/nodes/{nodeId}/telemetry", async (string nodeId, INodeRepository repo, CancellationToken ct, int limit = 60) =>
        {
            if (!await repo.NodeExistsAsync(nodeId, ct)) return Results.NotFound();
            var rows = await repo.GetTelemetryAsync(nodeId, Math.Clamp(limit, 1, 300), ct);
            return Results.Ok(rows.Select(NodeMapper.ToSample).ToList());
        });

        api.MapPut("/nodes/{nodeId}/capabilities", async (
            string nodeId,
            UpdateNodeCapabilitiesRequest req,
            INodeRepository repo,
            IRealtimeBroadcaster broadcaster,
            CancellationToken ct) =>
        {
            if (req.Capabilities is null)
                return Results.BadRequest(new { error = "Capabilities are required." });
            if (req.Capabilities.Any(c => c is null || string.IsNullOrWhiteSpace(c.Key)))
                return Results.BadRequest(new { error = "Capability key is required." });

            var caps = req.Capabilities
                .Select(c => new NodeCapability
                {
                    NodeId = nodeId,
                    Key = c.Key.Trim(),
                    Value = string.IsNullOrWhiteSpace(c.Value) ? "true" : c.Value.Trim(),
                    IsSimulated = c.IsSimulated
                })
                .ToList();

            var updated = await repo.UpdateCapabilitiesAsync(nodeId, caps, ct);
            if (updated is null) return Results.NotFound();

            var evt = new NodeEvent
            {
                NodeId = nodeId,
                EventType = NodeEventType.CapabilitiesUpdated,
                Message = $"Updated capabilities ({updated.Capabilities.Count}): " +
                          string.Join(", ", updated.Capabilities.Select(c => c.Key)),
                OccurredAtUtc = DateTimeOffset.UtcNow
            };
            await repo.AddEventAsync(evt, ct);

            await broadcaster.BroadcastNodeUpdatedAsync(NodeMapper.ToSummary(updated), ct);
            await broadcaster.BroadcastNodeEventLoggedAsync(NodeMapper.ToEventDto(evt), ct);

            return Results.Ok(NodeMapper.ToSummary(updated));
        });
    }
}
