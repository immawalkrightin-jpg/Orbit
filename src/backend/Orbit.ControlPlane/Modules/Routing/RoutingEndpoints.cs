using Orbit.Contracts.Routing;
using Orbit.ControlPlane.Hubs;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Routing;

public static class RoutingEndpoints
{
    public static void MapRoutingEndpoints(this IEndpointRouteBuilder app)
    {
        app.Map("/route/{workloadName}/{**path}", (HttpContext ctx, string workloadName, string? path, TrafficRouterService router, CancellationToken ct) =>
            router.RouteAsync(ctx, workloadName, path, ct));

        app.Map("/route/{workloadName}", (HttpContext ctx, string workloadName, TrafficRouterService router, CancellationToken ct) =>
            router.RouteAsync(ctx, workloadName, null, ct));

        var api = app.MapGroup("/api");

        api.MapGet("/routing/policies", async (IWorkloadRepository workloads, IRoutingPolicyRepository policies, CancellationToken ct) =>
        {
            var all = await workloads.GetAllWorkloadsAsync(ct);
            var policyMap = (await policies.GetAllPoliciesAsync(ct)).ToDictionary(p => p.WorkloadId, StringComparer.Ordinal);

            var result = all
                .Select(w => policyMap.TryGetValue(w.WorkloadId, out var policy)
                    ? new RoutingPolicyDto(w.WorkloadId, w.Name, policy.Strategy, policy.UpdatedAtUtc)
                    : new RoutingPolicyDto(w.WorkloadId, w.Name, TrafficRouterSelector.DefaultStrategyName, w.CreatedAtUtc))
                .ToList();

            return Results.Ok(result);
        });

        api.MapPut("/workloads/{workloadId}/routing-policy", async (
            string workloadId,
            UpdateRoutingPolicyRequest req,
            IWorkloadRepository workloads,
            IRoutingPolicyRepository policies,
            TrafficRouterSelector selector,
            TrafficRouterService router,
            IRealtimeBroadcaster broadcaster,
            CancellationToken ct) =>
        {
            var workload = await workloads.GetWorkloadAsync(workloadId, ct);
            if (workload is null) return Results.NotFound();

            var requested = req.Strategy?.Trim();
            var canonical = selector.StrategyNames.FirstOrDefault(n => string.Equals(n, requested, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                return Results.BadRequest(new
                {
                    error = $"Unknown routing strategy '{req.Strategy}'. Valid strategies: {string.Join(", ", selector.StrategyNames)}."
                });
            }

            var saved = await policies.UpsertPolicyAsync(workloadId, canonical, ct);

            var snapshot = (await router.BuildRoutingSnapshotsAsync(workloadId, ct)).FirstOrDefault();
            if (snapshot is not null)
                await broadcaster.BroadcastRoutingStatsUpdatedAsync(snapshot, ct);

            return Results.Ok(new RoutingPolicyDto(workload.WorkloadId, workload.Name, saved.Strategy, saved.UpdatedAtUtc));
        });

        api.MapGet("/routing/stats", async (TrafficRouterService router, string? workloadId, CancellationToken ct) =>
            Results.Ok(await router.BuildRoutingSnapshotsAsync(workloadId, ct)));
    }
}
