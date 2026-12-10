using System;
using System.Collections.Generic;
using System.Text.Json;
using Orbit.Domain.Nodes;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

/// <summary>A node plus the capacity currently held by active, non-expired leases.</summary>
public sealed record NodeCapacitySnapshot(WorkerNode Node, int ReservedCpuCores, long ReservedRamMb, bool HasActiveExclusiveGpu)
{
    public int AvailableCpuCores => Math.Max(0, Node.TotalCpuCores - ReservedCpuCores);
    public long AvailableRamMb => Math.Max(0L, Node.TotalRamMb - ReservedRamMb);
}

public sealed record NodeEvaluation(
    string NodeId,
    bool Eligible,
    double? Score,
    List<string> RejectionReasons,
    Dictionary<string, double> ScoreBreakdown);

public sealed record SchedulingOutcome(
    string StrategyName,
    string? SelectedNodeId,
    bool Succeeded,
    string Summary,
    List<NodeEvaluation> Evaluations)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Builds a persistable audit record of this outcome.</summary>
    public PlacementDecision ToDecision(string workloadId, DateTimeOffset decidedAtUtc) => new()
    {
        DecisionId = $"dec-{Guid.NewGuid():N}",
        WorkloadId = workloadId,
        StrategyName = StrategyName,
        SelectedNodeId = SelectedNodeId,
        Succeeded = Succeeded,
        Summary = Summary,
        EvaluationsJson = JsonSerializer.Serialize(Evaluations, JsonOptions),
        DecidedAtUtc = decidedAtUtc,
    };
}
