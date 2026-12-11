using System;
using System.Collections.Generic;
using System.Linq;

namespace Orbit.Domain.Routing;

public sealed class LeastConnectionsRoutingStrategy : IRoutingStrategy
{
    public string Name => "LeastConnections";

    public RoutingCandidate? Select(string workloadKey, IReadOnlyList<RoutingCandidate> eligible)
    {
        if (eligible.Count == 0) return null;

        return eligible
            .OrderBy(c => c.ActiveConnections)
            .ThenBy(c => c.EwmaLatencyMs ?? 0.0)
            .ThenBy(c => c.InstanceId, StringComparer.Ordinal)
            .First();
    }
}
