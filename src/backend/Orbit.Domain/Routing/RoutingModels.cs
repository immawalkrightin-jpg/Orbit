using System;

namespace Orbit.Domain.Routing;

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen
}

public sealed class WorkloadRoutingPolicy
{
    public required string WorkloadId { get; set; }
    public string Strategy { get; set; } = "RoundRobin";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed record RoutingCandidate(
    string InstanceId,
    string WorkloadId,
    string NodeId,
    string Host,
    int Port,
    int ActiveConnections,
    double? EwmaLatencyMs,
    double? NodeCpuPercent,
    CircuitState CircuitState,
    bool IsHealthProbePassing);

public sealed record InstanceMetricsSnapshot(
    string InstanceId,
    int ActiveConnections,
    long TotalRequests,
    long TotalErrors,
    double? EwmaLatencyMs,
    double? P50LatencyMs,
    double? P95LatencyMs,
    bool IsHealthProbePassing,
    DateTimeOffset? LastProbedUtc);
