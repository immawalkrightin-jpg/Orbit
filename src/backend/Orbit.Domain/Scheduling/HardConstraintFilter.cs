using System;
using System.Collections.Generic;
using System.Linq;
using Orbit.Domain.Nodes;
using Orbit.Domain.Workloads;

namespace Orbit.Domain.Scheduling;

/// <summary>
/// Hard placement rules. Every rule is checked (no short-circuit) so the caller
/// gets the complete list of reasons a node was rejected. Empty list = eligible.
/// </summary>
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

        // 1. Liveness
        if (node.Status != NodeStatus.Online)
            reasons.Add($"Node is {node.Status} (must be Online)");

        // 2. Runtime
        var runtimeKey = $"runtime.{spec.Runtime}";
        if (!keys.Contains(runtimeKey))
            reasons.Add($"Missing runtime capability '{runtimeKey}'");

        // 3. Declared capabilities
        foreach (var key in spec.GetRequiredCapabilities())
        {
            if (!keys.Contains(key))
                reasons.Add($"Missing required capability '{key}'");
        }

        // 4. Exclusive GPU
        if (spec.ExclusiveGpu)
        {
            if (!keys.Contains(GpuCapabilityKey))
                reasons.Add($"Missing required capability '{GpuCapabilityKey}' for exclusive GPU");
            if (candidate.HasActiveExclusiveGpu)
                reasons.Add("Exclusive GPU is already leased");
        }

        // 5. CPU
        if (candidate.AvailableCpuCores < spec.MinCpuCores)
            reasons.Add($"Insufficient free CPU cores (need {spec.MinCpuCores}, available {candidate.AvailableCpuCores})");

        // 6. RAM
        if (candidate.AvailableRamMb < spec.MinRamMb)
            reasons.Add($"Insufficient free RAM (need {spec.MinRamMb} MB, available {candidate.AvailableRamMb} MB)");

        return reasons;
    }
}
