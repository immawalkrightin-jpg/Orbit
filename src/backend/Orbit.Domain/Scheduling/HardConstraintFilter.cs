using System;
using System.Collections.Generic;
using System.Linq;
using Orbit.Domain.Nodes;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

public static class HardConstraintFilter
{
    public const string GpuCapabilityKey = "gpu.cuda";

    public static List<string> Evaluate(WorkloadSpec spec, NodeCapacitySnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(candidate);

        var node = candidate.Node;
        var reasons = new List<string>();
        var keys = new HashSet<string>(
            node.Capabilities.Select(c => c.Key),
            StringComparer.OrdinalIgnoreCase);

        if (node.Status != NodeStatus.Online)
            reasons.Add($"Node is {node.Status} (must be Online)");

        var runtimeKey = $"runtime.{spec.Runtime}";
        if (!keys.Contains(runtimeKey))
            reasons.Add($"Missing runtime capability '{runtimeKey}'");

        foreach (var key in spec.GetRequiredCapabilities())
        {
            if (!keys.Contains(key))
                reasons.Add($"Missing required capability '{key}'");
        }

        if (spec.ExclusiveGpu)
        {
            if (!keys.Contains(GpuCapabilityKey))
                reasons.Add($"Missing required capability '{GpuCapabilityKey}' for exclusive GPU");
            if (candidate.HasActiveExclusiveGpu)
                reasons.Add("Exclusive GPU is already leased");
        }

        if (candidate.AvailableCpuCores < spec.MinCpuCores)
            reasons.Add($"Insufficient free CPU cores (need {spec.MinCpuCores}, available {candidate.AvailableCpuCores})");

        if (candidate.AvailableRamMb < spec.MinRamMb)
            reasons.Add($"Insufficient free RAM (need {spec.MinRamMb} MB, available {candidate.AvailableRamMb} MB)");

        return reasons;
    }
}
