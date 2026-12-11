using System;
using System.Collections.Generic;
using System.Linq;

namespace Orbit.Domain.Routing;

public sealed class TrafficRouterSelector
{
    public const string DefaultStrategyName = "RoundRobin";

    private readonly Dictionary<string, IRoutingStrategy> _strategies;

    public TrafficRouterSelector(IEnumerable<IRoutingStrategy> strategies)
    {
        _strategies = new Dictionary<string, IRoutingStrategy>(StringComparer.OrdinalIgnoreCase);
        foreach (var strategy in strategies)
            _strategies[strategy.Name] = strategy;

        if (!_strategies.ContainsKey(DefaultStrategyName))
            throw new InvalidOperationException($"Routing strategy '{DefaultStrategyName}' is not registered.");

        StrategyNames = _strategies.Values.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<string> StrategyNames { get; }

    public (string StrategyName, RoutingCandidate? Selected) Select(
        string workloadKey, string? strategyName, IReadOnlyList<RoutingCandidate> eligible)
    {
        var strategy = !string.IsNullOrWhiteSpace(strategyName) && _strategies.TryGetValue(strategyName.Trim(), out var found)
            ? found
            : _strategies[DefaultStrategyName];

        return (strategy.Name, strategy.Select(workloadKey, eligible));
    }
}
