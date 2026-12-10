using Orbit.Contracts.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.Domain.Nodes;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Nodes;

public static class NodeEndpoints
{
    private const string Stage = "v0.1-discovery";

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
            ["infrastructure"] = true, ["workloads"] = false, ["routing"] = false,
            ["loadout"] = false, ["digitalTwin"] = false, ["mlops"] = false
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
    }
}
