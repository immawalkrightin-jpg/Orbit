using System.Collections.Generic;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

public sealed class FirstFitStrategy : ISchedulingStrategy
{
    public const string StrategyName = "FirstFit";

    public string Name => StrategyName;

    public (double Score, Dictionary<string, double> Breakdown) Score(WorkloadSpec spec, NodeCapacitySnapshot candidate) =>
        (100.0, new Dictionary<string, double> { ["firstFit"] = 100.0 });
}
