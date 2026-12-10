using System.Text.Json;
using Orbit.Contracts.Workloads;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Workloads;

public static class WorkloadMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static WorkloadSummaryDto ToSummary(WorkloadSpec spec, int activeInstances) => new(
        spec.WorkloadId, spec.Name, spec.Runtime, spec.Artifact, spec.Arguments, spec.HealthPath,
        spec.Replicas, spec.MinCpuCores, spec.MinRamMb,
        spec.GetRequiredCapabilities().ToList(),
        spec.ExclusiveGpu, spec.PreferLowLoad, spec.PreferLowRtt, spec.SchedulingStrategy,
        spec.CreatedAtUtc, activeInstances);

    public static ResourceLeaseDto ToDto(ResourceLease lease) => new(
        lease.LeaseId, lease.InstanceId, lease.NodeId, lease.ReservedCpuCores, lease.ReservedRamMb,
        lease.ExclusiveGpu, lease.ExpiresAtUtc, lease.IsActive);

    public static DeploymentInstanceDto ToDto(DeploymentInstance instance, string workloadName) => new(
        instance.InstanceId, instance.WorkloadId, workloadName, instance.NodeId, instance.Status.ToString(),
        instance.Host, instance.Port, instance.ProcessId, instance.Message,
        instance.CreatedAtUtc, instance.UpdatedAtUtc,
        instance.Lease is null ? null : ToDto(instance.Lease));

    public static PlacementDecisionDto ToDto(PlacementDecision decision) => new(
        decision.DecisionId, decision.WorkloadId, decision.StrategyName, decision.SelectedNodeId,
        decision.Succeeded, decision.Summary, decision.DecidedAtUtc, ParseEvaluations(decision.EvaluationsJson));

    private static List<NodeEvaluationDto> ParseEvaluations(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<NodeEvaluationDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
