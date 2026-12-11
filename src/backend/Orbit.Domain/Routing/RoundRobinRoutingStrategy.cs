using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Orbit.Domain.Routing;

public sealed class RoundRobinRoutingStrategy : IRoutingStrategy
{
    private sealed class Counter
    {
        public long Value;
    }

    private readonly ConcurrentDictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    public string Name => "RoundRobin";

    public RoutingCandidate? Select(string workloadKey, IReadOnlyList<RoutingCandidate> eligible)
    {
        if (eligible.Count == 0) return null;

        var sorted = eligible.OrderBy(c => c.InstanceId, StringComparer.Ordinal).ToList();
        var counter = _counters.GetOrAdd(workloadKey, _ => new Counter());
        var index = Interlocked.Increment(ref counter.Value);
        var slot = (int)(((index - 1) % sorted.Count + sorted.Count) % sorted.Count);
        return sorted[slot];
    }
}
