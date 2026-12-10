using Orbit.Domain.Nodes;

namespace Orbit.ControlPlane.Modules.Nodes;

public class NodeHealthEvaluator
{
    public NodeStatus Evaluate(
        NodeStatus currentStatus,
        DateTimeOffset lastSeenUtc,
        DateTimeOffset nowUtc,
        TimeSpan degradedAfter,
        TimeSpan offlineAfter)
    {
        var elapsed = nowUtc - lastSeenUtc;
        if (elapsed >= offlineAfter) return NodeStatus.Offline;
        if (elapsed >= degradedAfter) return NodeStatus.Degraded;
        return currentStatus;
    }
}
