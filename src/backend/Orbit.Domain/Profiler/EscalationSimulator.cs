using System.Globalization;
using Orbit.Contracts.Profiler;
using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;

namespace Orbit.Domain.Profiler;

/// <summary>
/// Analytical (closed-form) multi-stage escalation model. It never generates load: every tier is computed
/// from the computational profile and the capacity of the eligible virtual cluster nodes.
/// </summary>
public static class EscalationSimulator
{
    private const double GbToMb = 1024.0;
    private const double DefaultGpuVramMb = 12288.0;
    private const double BandwidthMbpsPerNode = 1000.0;
    private const double DefaultRttMs = 5.0;
    private const double MaxUtil = 1.6;
    private const string VirtualGpuNodeId = "virtual-gpu-node";

    private static readonly int[] DefaultTiers = [10, 25, 50, 100, 200, 400];

    public static EscalationReportDto Simulate(
        ComputationalProfileDto profile,
        IReadOnlyList<NodeCapacitySnapshot> clusterNodes,
        IReadOnlyList<int>? rpsTiers = null,
        string? optimizationSimulation = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        clusterNodes ??= [];

        var tiers = (rpsTiers is { Count: > 0 } ? rpsTiers : DefaultTiers)
            .Select(t => Math.Clamp(t, 1, 5000))
            .Distinct()
            .Order()
            .ToList();

        // Working copy of the profile numbers that what-if mitigations may adjust.
        var baseLatencyMs = profile.BaseLatencyMs;
        var cpuCostMs = profile.CpuCostMsPerRequest;
        var payloadKb = profile.PayloadKbPerRequest;
        var ramPerUserMb = profile.RamPerConcurrentUserMb;
        var exponent = profile.ScalingExponent;
        var minVramMb = (double)profile.RecommendedMinVramMb;
        var gpuDemandFactor = 1.0;
        var nodes = clusterNodes.ToList();

        var applied = (optimizationSimulation ?? "none").Trim().ToLowerInvariant();
        switch (applied)
        {
            case "compress-3d":
                payloadKb *= 0.35;
                gpuDemandFactor = 0.55;
                minVramMb *= 0.55;
                exponent = Math.Max(1.08, exponent - 0.25);
                baseLatencyMs *= 0.75;
                break;
            case "quantize-model":
                minVramMb *= 0.5;
                cpuCostMs *= 0.6;
                baseLatencyMs *= 0.6;
                exponent = Math.Max(1.1, exponent - 0.22);
                break;
            case "optimize-media":
                payloadKb *= 0.4;
                ramPerUserMb *= 0.65;
                exponent = Math.Max(1.05, exponent - 0.18);
                break;
            case "add-gpu-node":
                nodes.Add(new NodeCapacitySnapshot(CreateVirtualGpuNode(), 0, 0, false));
                break;
            default:
                applied = "none";
                break;
        }

        var requiresGpu = profile.RequiresGpu;
        var eligible = nodes
            .Where(n => n.Node.Status == NodeStatus.Online && (!requiresGpu || HasGpu(n.Node)))
            .ToList();
        var eligibleIds = eligible.Select(n => n.Node.NodeId).ToList();
        var topFactor = profile.OptimizationFactors?.FirstOrDefault();

        if (eligible.Count == 0)
            return NoEligibleNodes(profile, applied, tiers, requiresGpu);

        var totalCpuCores = Math.Max(1.0, eligible.Sum(n => (double)n.AvailableCpuCores));
        var totalRamMb = Math.Max(1.0, eligible.Sum(n => (double)n.AvailableRamMb));
        var gpuNodes = eligible.Where(n => HasGpu(n.Node)).ToList();
        var gpuNodeCount = Math.Max(1, gpuNodes.Count);
        var totalVramMb = Math.Max(1.0, gpuNodes.Sum(n => GpuVramMb(n.Node)));
        var totalBandwidthMbps = eligible.Count * BandwidthMbpsPerNode;
        var avgRttMs = eligible.Average(n => n.Node.LastRttMs ?? DefaultRttMs);

        var results = new List<EscalationTierDto>();
        foreach (var rps in tiers)
        {
            var scaleMultiplier = Math.Round(rps / (double)tiers[0], 2);
            var users = Math.Max(1, (int)Math.Ceiling(rps * (baseLatencyMs / 1000.0) * 1.4));

            var cpuUtil = Math.Min(MaxUtil, rps * cpuCostMs / (totalCpuCores * 1000.0) + 0.06);
            var ramUtil = Math.Min(MaxUtil, (profile.RecommendedMinRamMb + users * ramPerUserMb) / totalRamMb);
            var gpuUtil = requiresGpu
                ? Math.Min(MaxUtil,
                    minVramMb * (1.0 + users * 0.035) / Math.Max(1.0, totalVramMb)
                    + rps * cpuCostMs * 0.85 * gpuDemandFactor / (gpuNodeCount * 1400.0))
                : 0.0;
            var bwUtil = Math.Min(MaxUtil, rps * payloadKb * 8.0 / 1000.0 / totalBandwidthMbps);

            var peakUtil = Math.Max(Math.Max(cpuUtil, ramUtil), Math.Max(gpuUtil, bwUtil));
            var bottleneck = peakUtil < 0.65 ? "None" : PickBottleneck(cpuUtil, ramUtil, gpuUtil, bwUtil, peakUtil);

            var pressure = Math.Pow(Math.Clamp(peakUtil, 0.0, 0.96), exponent);
            var queueFactor = 1.0 / Math.Max(0.08, 1.0 - pressure);
            var overloadExtra = peakUtil > 0.92 ? (peakUtil - 0.92) * 850.0 : 0.0;

            var p50 = Math.Round(avgRttMs + baseLatencyMs * (0.85 + 0.35 * queueFactor) + overloadExtra * 0.4, 1);
            var p95 = Math.Round(avgRttMs + baseLatencyMs * (1.15 + 0.85 * queueFactor) + overloadExtra * 1.0, 1);
            var p99 = Math.Round(avgRttMs + baseLatencyMs * (1.35 + 1.35 * queueFactor) + overloadExtra * 1.6, 1);
            var errorRate = peakUtil <= 0.85 ? 0.0 : Math.Round(Math.Clamp((peakUtil - 0.85) * 140.0, 0.0, 100.0), 1);

            var status = peakUtil >= 0.90 || errorRate >= 5.0
                ? "Saturated"
                : peakUtil >= 0.68 || p95 > baseLatencyMs * 3.0 ? "Degraded" : "Healthy";

            results.Add(new EscalationTierDto(
                scaleMultiplier, rps, users,
                Pct(cpuUtil), Pct(ramUtil), Pct(gpuUtil), Pct(bwUtil),
                p50, p95, p99, errorRate, bottleneck, status));
        }

        var breaking = results.FirstOrDefault(t => t.Status == "Saturated");
        int? breakingPointRps = breaking?.TargetRps;
        var dominant = breaking?.PrimaryBottleneck
            ?? results.LastOrDefault(t => t.PrimaryBottleneck != "None")?.PrimaryBottleneck
            ?? "None";
        if (dominant == "None" && breaking is not null) dominant = results.Last(t => t.TargetRps >= breaking.TargetRps).PrimaryBottleneck;

        var summary = BuildSummary(profile, applied, eligible.Count, breakingPointRps, dominant, topFactor, tiers[^1]);

        return new EscalationReportDto(
            profile.ProjectName, applied, eligible.Count, eligibleIds, breakingPointRps, dominant, summary, results);
    }

    private static EscalationReportDto NoEligibleNodes(
        ComputationalProfileDto profile, string applied, List<int> tiers, bool requiresGpu)
    {
        var bottleneck = requiresGpu ? "GPU / VRAM" : "CPU";
        var results = tiers.Select(rps => new EscalationTierDto(
            Math.Round(rps / (double)tiers[0], 2), rps, 0, 0, 0, 0, 0, 0, 0, 0, 100.0, bottleneck, "Saturated")).ToList();

        var reason = requiresGpu
            ? "no online node advertises a GPU capability (gpu.*), which this project requires"
            : "no node is currently online";
        var summary = $"No node can host '{profile.ProjectName}': {reason}. " +
                      "Bring a matching worker online or add a GPU node, then re-run the simulation.";

        return new EscalationReportDto(
            profile.ProjectName, applied, 0, [], tiers[0], bottleneck, summary, results);
    }

    private static string BuildSummary(
        ComputationalProfileDto profile, string applied, int eligibleCount, int? breakingPointRps,
        string dominant, OptimizationFactorDto? topFactor, int highestTier)
    {
        var nodeText = eligibleCount == 1 ? "1 eligible node" : $"{eligibleCount} eligible nodes";
        var mitigation = applied == "none" ? "" : $" (with '{applied}' applied)";

        string head;
        if (breakingPointRps is { } rps)
        {
            head = $"'{profile.ProjectName}' saturates {nodeText} at {rps} RPS{mitigation}, limited by {dominant}.";
        }
        else
        {
            head = $"'{profile.ProjectName}' stays within limits on {nodeText} up to {highestTier} RPS{mitigation}" +
                   (dominant == "None" ? "." : $", with {dominant} as the tightest resource.");
        }

        if (topFactor is null) return head;

        var impact = topFactor.ImpactPercent.ToString("0.0", CultureInfo.InvariantCulture);
        return $"{head} The #1 optimization factor is {topFactor.Factor} ({impact}% of the profile): {topFactor.RecommendedPipelineFix}";
    }

    private static string PickBottleneck(double cpu, double ram, double gpu, double bw, double peak)
    {
        if (cpu >= peak) return "CPU";
        if (ram >= peak) return "RAM";
        if (gpu >= peak) return "GPU / VRAM";
        return "Network Payload";
    }

    private static double Pct(double util) => Math.Round(util * 100.0, 1);

    private static bool HasGpu(WorkerNode node) =>
        node.Capabilities.Any(c => c.Key.StartsWith("gpu", StringComparison.OrdinalIgnoreCase));

    private static double GpuVramMb(WorkerNode node)
    {
        var cap = node.Capabilities.FirstOrDefault(c => c.Key.Equals("gpu.vram_gb", StringComparison.OrdinalIgnoreCase));
        return cap is not null && double.TryParse(cap.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) && gb > 0
            ? gb * GbToMb
            : DefaultGpuVramMb;
    }

    private static WorkerNode CreateVirtualGpuNode() => new()
    {
        NodeId = VirtualGpuNodeId,
        DisplayName = "Virtual GPU node (what-if)",
        Hostname = "virtual",
        Region = "what-if",
        TotalCpuCores = 16,
        TotalRamMb = 32768,
        Status = NodeStatus.Online,
        LastRttMs = 6,
        Capabilities =
        [
            new NodeCapability { NodeId = VirtualGpuNodeId, Key = "gpu.cuda", Value = "true", IsSimulated = true },
            new NodeCapability { NodeId = VirtualGpuNodeId, Key = "gpu.vram_gb", Value = "16", IsSimulated = true },
        ]
    };
}
