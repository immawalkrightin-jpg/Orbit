namespace Orbit.Contracts.Workloads;

public record CreateWorkloadRequest(
    string Name,
    string Runtime,
    string Artifact,
    string? Arguments,
    string HealthPath,
    int Replicas,
    int MinCpuCores,
    long MinRamMb,
    List<string> RequiredCapabilities,
    bool ExclusiveGpu,
    bool PreferLowLoad,
    bool PreferLowRtt,
    string SchedulingStrategy);

public record WorkloadSummaryDto(
    string WorkloadId,
    string Name,
    string Runtime,
    string Artifact,
    string? Arguments,
    string HealthPath,
    int Replicas,
    int MinCpuCores,
    long MinRamMb,
    List<string> RequiredCapabilities,
    bool ExclusiveGpu,
    bool PreferLowLoad,
    bool PreferLowRtt,
    string SchedulingStrategy,
    DateTimeOffset CreatedAtUtc,
    int ActiveInstances);

public record ResourceLeaseDto(
    string LeaseId,
    string InstanceId,
    string NodeId,
    int ReservedCpuCores,
    long ReservedRamMb,
    bool ExclusiveGpu,
    DateTimeOffset ExpiresAtUtc,
    bool IsActive);

public record DeploymentInstanceDto(
    string InstanceId,
    string WorkloadId,
    string WorkloadName,
    string NodeId,
    string Status,
    string? Host,
    int? Port,
    int? ProcessId,
    string Message,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ResourceLeaseDto? Lease);

public record NodeEvaluationDto(
    string NodeId,
    bool Eligible,
    double? Score,
    List<string> RejectionReasons,
    Dictionary<string, double> ScoreBreakdown);

public record PlacementDecisionDto(
    string DecisionId,
    string WorkloadId,
    string StrategyName,
    string? SelectedNodeId,
    bool Succeeded,
    string Summary,
    DateTimeOffset DecidedAtUtc,
    List<NodeEvaluationDto> Evaluations);

public record PreviewPlacementRequest(
    string? WorkloadId = null,
    string? Runtime = null,
    int? MinCpuCores = null,
    long? MinRamMb = null,
    List<string>? RequiredCapabilities = null,
    bool? ExclusiveGpu = null,
    bool? PreferLowLoad = null,
    bool? PreferLowRtt = null,
    string? StrategyOverride = null);
