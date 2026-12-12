using Microsoft.EntityFrameworkCore;
using Orbit.Contracts.Workloads;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Workloads;

public record DeployWorkloadRequest(string? StrategyOverride = null);

public record DeployWorkloadResponse(
    bool Succeeded, string Message, PlacementDecisionDto Decision, DeploymentInstanceDto? Instance);

public static class WorkloadEndpoints
{
    private const string FirstFit = "FirstFit";
    private const string ResourceAware = "ResourceAware";
    private const string Predictive = "Predictive";

    public static void MapWorkloadEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/workloads", async (CreateWorkloadRequest req, IWorkloadRepository repo, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Invalid("Name is required.");
            if (string.IsNullOrWhiteSpace(req.Artifact)) return Invalid("Artifact is required.");

            var runtime = req.Runtime?.Trim().ToLowerInvariant();
            if (runtime is not ("process" or "docker")) return Invalid("Runtime must be 'process' or 'docker'.");
            if (req.MinCpuCores < 1) return Invalid("MinCpuCores must be at least 1.");
            if (req.MinRamMb < 32) return Invalid("MinRamMb must be at least 32.");
            if (req.Replicas < 1) return Invalid("Replicas must be at least 1.");

            var strategy = string.IsNullOrWhiteSpace(req.SchedulingStrategy) ? ResourceAware : req.SchedulingStrategy.Trim();
            if (!IsKnownStrategy(strategy)) return Invalid($"SchedulingStrategy must be '{FirstFit}', '{ResourceAware}', or '{Predictive}'.");

            var spec = new WorkloadSpec
            {
                WorkloadId = Guid.NewGuid().ToString("N"),
                Name = req.Name.Trim(),
                Runtime = runtime,
                Artifact = req.Artifact.Trim(),
                Arguments = string.IsNullOrWhiteSpace(req.Arguments) ? null : req.Arguments,
                HealthPath = string.IsNullOrWhiteSpace(req.HealthPath) ? "/health" : req.HealthPath.Trim(),
                Replicas = req.Replicas,
                MinCpuCores = req.MinCpuCores,
                MinRamMb = req.MinRamMb,
                ExclusiveGpu = req.ExclusiveGpu,
                PreferLowLoad = req.PreferLowLoad,
                PreferLowRtt = req.PreferLowRtt,
                SchedulingStrategy = strategy,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            spec.SetRequiredCapabilities(req.RequiredCapabilities ?? []);

            try
            {
                await repo.CreateWorkloadAsync(spec, ct);
            }
            catch (DbUpdateException)
            {
                return Results.Json(new { error = $"A workload named '{spec.Name}' already exists." }, statusCode: 409);
            }

            return Results.Created($"/api/workloads/{spec.WorkloadId}", WorkloadMapper.ToSummary(spec, 0));
        });

        api.MapGet("/workloads", async (IWorkloadRepository repo, CancellationToken ct) =>
        {
            var workloads = await repo.GetAllWorkloadsAsync(ct);
            var counts = await repo.GetActiveInstanceCountsAsync(ct);
            return workloads
                .Select(w => WorkloadMapper.ToSummary(w, counts.TryGetValue(w.WorkloadId, out var n) ? n : 0))
                .ToList();
        });

        api.MapPost("/workloads/preview-placement", async (
            PreviewPlacementRequest req, DeploymentOrchestrator orchestrator, CancellationToken ct) =>
        {
            var (decision, error, status) = await orchestrator.PreviewPlacementAsync(req, ct);
            return decision is null
                ? Results.Json(new { error }, statusCode: status)
                : Results.Ok(decision);
        });

        api.MapGet("/workloads/{workloadId}", async (string workloadId, IWorkloadRepository repo, CancellationToken ct) =>
        {
            var spec = await repo.GetWorkloadAsync(workloadId, ct);
            if (spec is null) return Results.NotFound();
            var counts = await repo.GetActiveInstanceCountsAsync(ct);
            return Results.Ok(WorkloadMapper.ToSummary(spec, counts.TryGetValue(workloadId, out var n) ? n : 0));
        });

        api.MapDelete("/workloads/{workloadId}", async (
            string workloadId, IWorkloadRepository repo, DeploymentOrchestrator orchestrator, CancellationToken ct) =>
        {
            if (await repo.GetWorkloadAsync(workloadId, ct) is null) return Results.NotFound();

            var active = (await repo.GetDeploymentsAsync(workloadId, ct))
                .Where(d => d.Status is DeploymentStatus.Pending or DeploymentStatus.Starting
                    or DeploymentStatus.Running or DeploymentStatus.Stopping)
                .ToList();
            foreach (var instance in active)
                await orchestrator.StopAsync(instance.InstanceId, "Workload deleted", ct);

            await repo.DeleteWorkloadAsync(workloadId, ct);
            return Results.NoContent();
        });

        api.MapPost("/workloads/{workloadId}/deploy", async (
            string workloadId, DeployWorkloadRequest? body, DeploymentOrchestrator orchestrator, CancellationToken ct) =>
        {
            var strategy = string.IsNullOrWhiteSpace(body?.StrategyOverride) ? null : body!.StrategyOverride!.Trim();
            if (strategy is not null && !IsKnownStrategy(strategy))
                return Invalid($"strategyOverride must be '{FirstFit}', '{ResourceAware}', or '{Predictive}'.");

            var result = await orchestrator.DeployAsync(workloadId, strategy, ct);
            if (result is null) return Results.NotFound();
            // The full placement trace is returned on failure too, so the UI can explain why.
            return Results.Json(result, statusCode: result.Succeeded ? 200 : 409);
        });

        api.MapGet("/workloads/{workloadId}/decisions", async (
            string workloadId, IWorkloadRepository repo, CancellationToken ct, int limit = 20) =>
        {
            if (await repo.GetWorkloadAsync(workloadId, ct) is null) return Results.NotFound();
            var decisions = await repo.GetDecisionsForWorkloadAsync(workloadId, Math.Clamp(limit, 1, 100), ct);
            return Results.Ok(decisions.Select(WorkloadMapper.ToDto).ToList());
        });

        api.MapGet("/deployments", async (IWorkloadRepository repo, CancellationToken ct, string? workloadId = null) =>
        {
            var names = (await repo.GetAllWorkloadsAsync(ct)).ToDictionary(w => w.WorkloadId, w => w.Name);
            var instances = await repo.GetDeploymentsAsync(workloadId, ct);
            return instances
                .Select(i => WorkloadMapper.ToDto(i, names.GetValueOrDefault(i.WorkloadId, i.WorkloadId)))
                .ToList();
        });

        api.MapPost("/deployments/{instanceId}/stop", async (
            string instanceId, DeploymentOrchestrator orchestrator, CancellationToken ct) =>
        {
            var dto = await orchestrator.StopAsync(instanceId, "Stopped via API", ct);
            return dto is null ? Results.NotFound() : Results.Ok(dto);
        });
    }

    private static bool IsKnownStrategy(string name) =>
        name.Equals(FirstFit, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(ResourceAware, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(Predictive, StringComparison.OrdinalIgnoreCase);

    private static IResult Invalid(string error) => Results.BadRequest(new { error });
}
