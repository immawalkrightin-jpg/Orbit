namespace Orbit.Contracts.Loadout;

public record StartExperimentRequest(
    string Name,
    string WorkloadId,
    string? RoutingStrategy,
    int TargetRps,
    int Concurrency,
    int DurationSeconds,
    int RampUpSeconds = 0,
    string RequestPath = "/work?cpuMs=15&memMb=2&delayMs=5",
    int? InjectFaultAtSecond = null);

public record NodeShareDto(string NodeId, long Requests, long Errors, double? AvgLatencyMs);

public record ExperimentSummaryMetricsDto(
    long TotalRequests,
    long SucceededRequests,
    long FailedRequests,
    double ErrorRatePercent,
    double AchievedRps,
    double? AvgLatencyMs,
    double? P50LatencyMs,
    double? P95LatencyMs,
    double? P99LatencyMs,
    double? NodeImbalanceStdDev,
    List<NodeShareDto> NodeBreakdown);

public record ExperimentRunDto(
    string ExperimentId,
    string Name,
    string WorkloadId,
    string WorkloadName,
    string SchedulingStrategy,
    string RoutingStrategy,
    int TargetRps,
    int Concurrency,
    int DurationSeconds,
    int RampUpSeconds,
    string RequestPath,
    int? InjectFaultAtSecond,
    bool FaultInjected,
    string Status,
    string Message,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    ExperimentSummaryMetricsDto Metrics);

public record ExperimentProgressDto(
    string ExperimentId,
    string Status,
    double ElapsedSeconds,
    int DurationSeconds,
    long CompletedRequests,
    long FailedRequests,
    double CurrentRps,
    double? LiveP95LatencyMs,
    bool FaultInjected);

public record ExperimentComparisonDto(List<ExperimentRunDto> Runs);
