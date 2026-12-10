using System.Collections.Generic;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

/// <summary>Scores a candidate that has already passed <see cref="HardConstraintFilter"/>. Higher is better.</summary>
public interface ISchedulingStrategy
{
    string Name { get; }

    (double Score, Dictionary<string, double> Breakdown) Score(WorkloadSpec spec, NodeCapacitySnapshot candidate);
}
