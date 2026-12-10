using System;
using System.Collections.Generic;
using System.Linq;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

/// <summary>
/// Weighted 0..100 score: CPU headroom (0.30), RAM headroom (0.30),
/// low load (0.25, if PreferLowLoad) and low RTT (0.15, if PreferLowRtt),
/// normalized by the sum of active weights. Only active components appear in the breakdown.
/// </summary>
public sealed class ResourceAwareStrategy : ISchedulingStrategy
{
    public const string StrategyName = "ResourceAware";

    private const double CpuWeight = 0.30;
    private const double RamWeight = 0.30;
    private const double LoadWeight = 0.25;
    private const double RttWeight = 0.15;

    private const double DefaultCpuPercent = 50.0;
    private const double DefaultRttMs = 50.0;
    private const double RttHalfScoreMs = 25.0;

    public string Name => StrategyName;

    public (double Score, Dictionary<string, double> Breakdown) Score(WorkloadSpec spec, NodeCapacitySnapshot candidate)
    {
        var node = candidate.Node;

        var parts = new List<(string Key, double Value, double Weight)>
        {
            ("cpuHeadroom", (double)candidate.AvailableCpuCores / Math.Max(1, node.TotalCpuCores) * 100.0, CpuWeight),
            ("ramHeadroom", (double)candidate.AvailableRamMb / Math.Max(1L, node.TotalRamMb) * 100.0, RamWeight),
        };

        if (spec.PreferLowLoad)
            parts.Add(("lowLoad", 100.0 - Math.Clamp(node.LatestCpuPercent ?? DefaultCpuPercent, 0.0, 100.0), LoadWeight));

        if (spec.PreferLowRtt)
            parts.Add(("lowRtt", 100.0 / (1.0 + Math.Max(0.0, node.LastRttMs ?? DefaultRttMs) / RttHalfScoreMs), RttWeight));

        var totalWeight = parts.Sum(p => p.Weight);
        var score = parts.Sum(p => p.Value * p.Weight) / totalWeight;

        var breakdown = new Dictionary<string, double>();
        foreach (var (key, value, _) in parts)
            breakdown[key] = Round(value);

        return (Round(score), breakdown);
    }

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
