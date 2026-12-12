using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.Contracts.Workloads;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Workloads;

public class DeploymentOrchestrator(
    IWorkloadRepository repo,
    WorkloadScheduler scheduler,
    IWorkerCommandDispatcher dispatcher,
    IRealtimeBroadcaster broadcaster,
    IOptions<TcpGatewayOptions> options,
    ILogger<DeploymentOrchestrator> logger)
{
    private readonly TcpGatewayOptions _options = options.Value;

    /// <summary>Returns null when the workload does not exist.</summary>
    public async Task<DeployWorkloadResponse?> DeployAsync(string workloadId, string? strategyOverride, CancellationToken ct)
    {
        var spec = await repo.GetWorkloadAsync(workloadId, ct);
        if (spec is null) return null;

        var now = DateTimeOffset.UtcNow;
        var snapshots = await repo.GetNodeCapacitySnapshotsAsync(now, ct);
        var outcome = scheduler.Schedule(spec, snapshots, strategyOverride);

        var decision = outcome.ToDecision(spec.WorkloadId, now);
        await repo.AddDecisionAsync(decision, ct);
        var decisionDto = WorkloadMapper.ToDto(decision);

        if (!outcome.Succeeded)
            return new DeployWorkloadResponse(false, outcome.Summary, decisionDto, null);

        var (acquired, instance, reason) =
            await repo.TryAcquireLeaseAndCreateInstanceAsync(spec, outcome.SelectedNodeId!, _options.LeaseTtl, ct);
        if (!acquired || instance is null)
            return new DeployWorkloadResponse(false, reason, decisionDto, null);

        var payload = new DeployWorkloadPayload(
            instance.InstanceId, spec.WorkloadId, spec.Name, spec.Runtime, spec.Artifact,
            spec.Arguments, spec.HealthPath, spec.MinCpuCores, spec.MinRamMb);

        var sent = await dispatcher.TrySendAsync(instance.NodeId, MessageType.DeployWorkload, payload, ct);
        if (!sent)
        {
            const string offline = "Worker is not connected on TCP gateway";
            // Moving to Failed also releases the lease, so capacity is free immediately.
            var failed = await repo.UpdateInstanceStatusAsync(
                instance.InstanceId, DeploymentStatus.Failed, offline, null, null, null, ct);
            var failedDto = WorkloadMapper.ToDto(failed ?? instance, spec.Name);
            await BroadcastAsync(failedDto, ct);
            return new DeployWorkloadResponse(false, offline, decisionDto, failedDto);
        }

        var starting = await repo.UpdateInstanceStatusAsync(
            instance.InstanceId, DeploymentStatus.Starting, "Deploy command sent to worker", null, null, null, ct);
        var startingDto = WorkloadMapper.ToDto(starting ?? instance, spec.Name);
        await BroadcastAsync(startingDto, ct);
        return new DeployWorkloadResponse(true, outcome.Summary, decisionDto, startingDto);
    }

    /// <summary>
    /// Read-only dry run of the scheduler against live capacity and active leases.
    /// Writes nothing, acquires no leases, sends no worker commands and broadcasts nothing.
    /// </summary>
    public async Task<(PlacementDecisionDto? Decision, string? Error, int StatusCode)> PreviewPlacementAsync(
        PreviewPlacementRequest req, CancellationToken ct)
    {
        string? strategyOverride = null;
        if (!string.IsNullOrWhiteSpace(req.StrategyOverride))
        {
            var candidate = req.StrategyOverride.Trim();
            if (!candidate.Equals("FirstFit", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Equals("ResourceAware", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Equals("Predictive", StringComparison.OrdinalIgnoreCase))
                return (null, "strategyOverride must be 'FirstFit', 'ResourceAware', or 'Predictive'.", 400);
            strategyOverride = candidate;
        }

        WorkloadSpec spec;
        if (!string.IsNullOrWhiteSpace(req.WorkloadId))
        {
            var loaded = await repo.GetWorkloadAsync(req.WorkloadId.Trim(), ct);
            if (loaded is null)
                return (null, $"Workload '{req.WorkloadId}' was not found.", 404);
            spec = loaded;
        }
        else
        {
            var runtime = string.IsNullOrWhiteSpace(req.Runtime) ? "process" : req.Runtime.Trim().ToLowerInvariant();
            if (runtime is not ("process" or "docker"))
                return (null, "runtime must be 'process' or 'docker'.", 400);

            var minCpu = req.MinCpuCores ?? 1;
            if (minCpu < 1) return (null, "minCpuCores must be at least 1.", 400);

            var minRam = req.MinRamMb ?? 256;
            if (minRam < 32) return (null, "minRamMb must be at least 32.", 400);

            // Ephemeral, in-memory only: never persisted.
            spec = new WorkloadSpec
            {
                WorkloadId = "preview",
                Name = "preview",
                Artifact = "preview",
                HealthPath = "/health",
                Replicas = 1,
                Runtime = runtime,
                MinCpuCores = minCpu,
                MinRamMb = minRam,
                ExclusiveGpu = req.ExclusiveGpu ?? false,
                PreferLowLoad = req.PreferLowLoad ?? true,
                PreferLowRtt = req.PreferLowRtt ?? true,
                SchedulingStrategy = "ResourceAware"
            };
            spec.SetRequiredCapabilities(req.RequiredCapabilities ?? []);
        }

        var now = DateTimeOffset.UtcNow;
        var snapshots = await repo.GetNodeCapacitySnapshotsAsync(now, ct);
        var outcome = scheduler.Schedule(spec, snapshots, strategyOverride);
        return (WorkloadMapper.ToDto(outcome.ToDecision(spec.WorkloadId, now)), null, 200);
    }

    /// <summary>Returns null when the instance does not exist.</summary>
    public async Task<DeploymentInstanceDto?> StopAsync(string instanceId, string reason, CancellationToken ct)
    {
        var instance = await repo.GetDeploymentAsync(instanceId, ct);
        if (instance is null) return null;

        var name = (await repo.GetWorkloadAsync(instance.WorkloadId, ct))?.Name ?? instance.WorkloadId;

        if (instance.Status is DeploymentStatus.Stopped or DeploymentStatus.Failed)
            return WorkloadMapper.ToDto(instance, name);

        var sent = await dispatcher.TrySendAsync(
            instance.NodeId, MessageType.StopWorkload, new StopWorkloadPayload(instanceId, reason), ct);

        var updated = sent
            ? await repo.UpdateInstanceStatusAsync(
                instanceId, DeploymentStatus.Stopping, "Stop command sent to worker", null, null, null, ct)
            : await repo.UpdateInstanceStatusAsync(
                instanceId, DeploymentStatus.Stopped, "Worker offline; marked stopped and lease released", null, null, null, ct);

        var dto = WorkloadMapper.ToDto(updated ?? instance, name);
        await BroadcastAsync(dto, ct);
        return dto;
    }

    private async Task BroadcastAsync(DeploymentInstanceDto dto, CancellationToken ct)
    {
        try
        {
            await broadcaster.BroadcastDeploymentUpdatedAsync(dto, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not broadcast deployment update for {InstanceId}.", dto.InstanceId);
        }
    }
}
