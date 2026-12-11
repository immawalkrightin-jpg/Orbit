using System;
using System.Collections.Generic;

namespace Orbit.Contracts.Routing;

public record RoutingPolicyDto(string WorkloadId, string WorkloadName, string Strategy, DateTimeOffset UpdatedAtUtc);

public record UpdateRoutingPolicyRequest(string Strategy);

public record InstanceRoutingStatsDto(
    string InstanceId,
    string WorkloadId,
    string NodeId,
    string Endpoint,
    string CircuitState,
    bool Healthy,
    int ActiveConnections,
    long TotalRequests,
    long TotalErrors,
    double? EwmaLatencyMs,
    double? P50LatencyMs,
    double? P95LatencyMs,
    DateTimeOffset? LastProbedUtc);

public record RoutingSnapshotDto(string WorkloadId, string WorkloadName, string Strategy, List<InstanceRoutingStatsDto> Instances);

public record TrafficPulseDto(
    string WorkloadId,
    string WorkloadName,
    string NodeId,
    string InstanceId,
    string Strategy,
    int RequestCount,
    int ErrorCount,
    int RetryCount,
    double AvgLatencyMs,
    DateTimeOffset CapturedAtUtc);
