using System.Collections.Generic;

namespace Orbit.Domain.Routing;

public interface IRoutingStrategy
{
    string Name { get; }

    RoutingCandidate? Select(string workloadKey, IReadOnlyList<RoutingCandidate> eligible);
}
