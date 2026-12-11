using System;
using System.Collections.Generic;
using System.Linq;

namespace Orbit.Domain.Routing;

public sealed class InfrastructureAwareEwmaStrategy : IRoutingStrategy
{
    private const double LatencyWeight = 0.50;
    private const double ConnectionWeight = 0.30;
    private const double CpuWeight = 0.20;

    public string Name => "InfrastructureAware";

    public static double ComputeCost(RoutingCandidate candidate)
    {
        var latencyScore = Math.Min(100.0, (candidate.EwmaLatencyMs ?? 25.0) / 5.0);
        var connectionScore = Math.Min(100.0, candidate.ActiveConnections * 20.0);
        var cpuScore = Math.Clamp(candidate.NodeCpuPercent ?? 50.0, 0.0, 100.0);
        return LatencyWeight * latencyScore + ConnectionWeight * connectionScore + CpuWeight * cpuScore;
    }

    public RoutingCandidate? Select(string workloadKey, IReadOnlyList<RoutingCandidate> eligible)
    {
        if (eligible.Count == 0) return null;

        return eligible
            .Select(c => (Candidate: c, Cost: ComputeCost(c)))
            .OrderBy(x => x.Cost)
            .ThenBy(x => x.Candidate.InstanceId, StringComparer.Ordinal)
            .First()
            .Candidate;
    }
}
