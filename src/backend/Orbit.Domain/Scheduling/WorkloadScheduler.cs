using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

/// <summary>
/// Pure, deterministic placement engine: hard-constraint filter, then strategy scoring,
/// then highest score wins with NodeId (ordinal, ascending) as the tie-break.
/// </summary>
public sealed class WorkloadScheduler
{
    public const string DefaultStrategyName = ResourceAwareStrategy.StrategyName;

    private readonly Dictionary<string, ISchedulingStrategy> _strategies = new(StringComparer.OrdinalIgnoreCase);

    public WorkloadScheduler(IEnumerable<ISchedulingStrategy> strategies)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        foreach (var strategy in strategies)
            _strategies[strategy.Name] = strategy;

        if (_strategies.Count == 0)
            throw new ArgumentException("At least one scheduling strategy must be registered.", nameof(strategies));
    }

    public IReadOnlyList<string> StrategyNames =>
        _strategies.Values.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    public SchedulingOutcome Schedule(
        WorkloadSpec spec,
        IReadOnlyList<NodeCapacitySnapshot> candidates,
        string? strategyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(candidates);

        var requested = string.IsNullOrWhiteSpace(strategyOverride) ? spec.SchedulingStrategy : strategyOverride;
        var (strategy, note) = Resolve(requested);

        var evaluations = new List<NodeEvaluation>(candidates.Count);
        foreach (var candidate in candidates.OrderBy(c => c.Node.NodeId, StringComparer.Ordinal))
        {
            var reasons = HardConstraintFilter.Evaluate(spec, candidate);
            if (reasons.Count > 0)
            {
                evaluations.Add(new NodeEvaluation(candidate.Node.NodeId, false, null, reasons, new Dictionary<string, double>()));
                continue;
            }

            var (score, breakdown) = strategy.Score(spec, candidate);
            evaluations.Add(new NodeEvaluation(candidate.Node.NodeId, true, score, new List<string>(), breakdown));
        }

        var eligible = evaluations.Where(e => e.Eligible).ToList();
        var winner = eligible
            .OrderByDescending(e => e.Score)
            .ThenBy(e => e.NodeId, StringComparer.Ordinal)
            .FirstOrDefault();

        string summary;
        if (candidates.Count == 0)
        {
            summary = $"{note}No candidate nodes are registered for workload '{spec.Name}'.";
        }
        else if (winner is null)
        {
            summary = $"{note}No eligible node for workload '{spec.Name}' using {strategy.Name}: " +
                      $"0 of {candidates.Count} node(s) passed hard constraints.";
        }
        else
        {
            var score = winner.Score!.Value.ToString("0.##", CultureInfo.InvariantCulture);
            summary = $"{note}Selected '{winner.NodeId}' for workload '{spec.Name}' using {strategy.Name} " +
                      $"(score {score}); {eligible.Count} of {candidates.Count} node(s) eligible.";
        }

        return new SchedulingOutcome(strategy.Name, winner?.NodeId, winner is not null, summary, evaluations);
    }

    private (ISchedulingStrategy Strategy, string Note) Resolve(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && _strategies.TryGetValue(requested.Trim(), out var found))
            return (found, "");

        var fallback = _strategies.TryGetValue(DefaultStrategyName, out var def)
            ? def
            : _strategies.Values.OrderBy(s => s.Name, StringComparer.Ordinal).First();

        return (fallback, $"Unknown strategy '{requested}'; fell back to {fallback.Name}. ");
    }
}
