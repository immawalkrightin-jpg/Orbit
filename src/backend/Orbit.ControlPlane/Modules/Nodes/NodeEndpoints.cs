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
            (await repo.GetAllNodesAsync(ct)).Select(ToSummary).ToList());

        api.MapGet("/nodes/events", async (INodeRepository repo, CancellationToken ct, int limit = 50) =>
            (await repo.GetRecentEventsAsync(Math.Clamp(limit, 1, 200), ct))
                .Select(e => new NodeEventDto(e.Id, e.NodeId, e.EventType.ToString(), e.Message, e.OccurredAtUtc))
                .ToList());

        api.MapGet("/nodes/{nodeId}", async (string nodeId, INodeRepository repo, CancellationToken ct) =>
        {
            var found = await repo.GetNodeWithLatestTelemetryAsync(nodeId, ct);
            if (found is null) return Results.NotFound();
            var (node, latest) = found.Value;
            return Results.Ok(new NodeDetailDto(ToSummary(node), node.RegisteredAtUtc,
                latest is null ? null : ToSample(latest)));
        });

        api.MapGet("/nodes/{nodeId}/telemetry", async (string nodeId, INodeRepository repo, CancellationToken ct, int limit = 60) =>
        {
            if (!await repo.NodeExistsAsync(nodeId, ct)) return Results.NotFound();
            var rows = await repo.GetTelemetryAsync(nodeId, Math.Clamp(limit, 1, 300), ct);
            return Results.Ok(rows.Select(ToSample).ToList());
        });
    }

    private static NodeSummaryDto ToSummary(WorkerNode n) => new(
        n.NodeId, n.DisplayName, n.Hostname, n.Region, n.Status.ToString(), n.TotalCpuCores, n.TotalRamMb,
        n.LastSeenUtc, n.LastRttMs, n.LatestCpuPercent, n.LatestUsedRamMb,
        n.Capabilities.OrderBy(c => c.Key).Select(c => new CapabilityDto(c.Key, c.Value, c.IsSimulated)).ToList());

    private static TelemetrySampleDto ToSample(NodeTelemetrySnapshot t) => new(
        t.NodeId, t.CapturedAtUtc, t.CpuUsagePercent, t.UsedRamMb, t.AvailableRamMb, t.RttMs);
}
