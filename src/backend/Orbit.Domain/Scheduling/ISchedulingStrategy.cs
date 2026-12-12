using System.Collections.Generic;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

public interface ISchedulingStrategy
{
    string Name { get; }

    (double Score, Dictionary<string, double> Breakdown) Score(WorkloadSpec spec, NodeCapacitySnapshot candidate);
}
