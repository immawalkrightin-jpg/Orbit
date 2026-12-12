using System.Globalization;
using Orbit.Contracts.Loadout;
using Orbit.Contracts.Mlops;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Profiler;

namespace Orbit.ControlPlane.Modules.Mlops;

/// <summary>
/// Deterministic, heuristic advisor used when the Python MLOps service is offline or too slow.
/// Same response shape as the ML-backed advisor so the UI does not need to care which one answered.
/// </summary>
public static class AnalyticalAdvisorFallback
{
    public const string SourceName = "analytical-fallback";
    public const string ChampionLabel = "AnalyticalFallback (ML service offline)";

    private const double BaseLatencyMs = 30.0;
    private const double NoGpuPenaltyMs = 18.0;
    private const double HotCpuThreshold = 70.0;
    private const string GpuCapabilityKey = "gpu.cuda";

    public static AdvisorChatResponse Build(
        string question,
        List<NodeSummaryDto> nodes,
        ComputationalProfileDto? profile,
        List<ExperimentRunDto> recentRuns)
    {
        nodes ??= new List<NodeSummaryDto>();
        recentRuns ??= new List<ExperimentRunDto>();

        var online = nodes.Where(n => IsStatus(n, "Online")).ToList();
        var unhealthy = nodes.Where(n => IsStatus(n, "Degraded") || IsStatus(n, "Offline")).ToList();

        // ---- per-node heuristic latency estimates (fastest first)
        var nodePredictions = online
            .Select(n => new AdvisorNodePredictionDto(n.NodeId, Math.Round(EstimateLatencyMs(n), 1)))
            .OrderBy(p => p.PredictedLatencyMs)
            .ToList();

        // ---- project-side optimizations from the computational profile
        var factors = profile?.OptimizationFactors ?? new List<OptimizationFactorDto>();
        var projectOptimizations = factors
            .OrderByDescending(f => Convert.ToDouble(f.ImpactPercent))
            .Select(f => new AdvisorOptimizationItemDto(
                f.Factor ?? string.Empty,
                f.Category ?? string.Empty,
                Math.Round(Convert.ToDouble(f.ImpactPercent), 1),
                f.RecommendedPipelineFix ?? string.Empty,
                WhatIfFor(f.Category)))
            .ToList();

        var suggestedWhatIf = projectOptimizations.FirstOrDefault(p => p.WhatIfKey is not null)?.WhatIfKey;

        // ---- infrastructure-side optimizations
        var infra = new List<AdvisorOptimizationItemDto>();

        if (unhealthy.Count > 0)
        {
            var share = 100.0 * unhealthy.Count / Math.Max(1, nodes.Count);
            infra.Add(new AdvisorOptimizationItemDto(
                "Recover degraded or offline nodes",
                "infrastructure",
                Math.Round(Math.Min(60.0, share), 1),
                $"{unhealthy.Count} of {nodes.Count} node(s) are not Online ({string.Join(", ", unhealthy.Select(n => n.DisplayName))}); " +
                "restore them or drain their workloads so capacity is not silently lost.",
                null));
        }

        var hot = online.Where(n => (n.LatestCpuPercent ?? 0.0) > HotCpuThreshold).ToList();
        if (hot.Count > 0)
        {
            var maxCpu = hot.Max(n => n.LatestCpuPercent ?? 0.0);
            infra.Add(new AdvisorOptimizationItemDto(
                "Relieve CPU-saturated nodes",
                "cpu",
                Math.Round(Math.Min(35.0, 10.0 + (maxCpu - HotCpuThreshold) * 0.8), 1),
                $"{string.Join(", ", hot.Select(n => n.DisplayName))} run above {HotCpuThreshold:0}% CPU; " +
                "move replicas to lighter nodes or add capacity before queueing inflates tail latency.",
                null));
        }

        var needsGpu = profile?.RequiresGpu == true ||
                       projectOptimizations.Any(p => p.WhatIfKey == "compress-3d");
        var gpuNodes = online.Where(HasGpu).ToList();
        var nonGpuNodes = online.Where(n => !HasGpu(n)).ToList();

        if (needsGpu && gpuNodes.Count == 0)
        {
            infra.Add(new AdvisorOptimizationItemDto(
                "Add a GPU-capable node",
                "gpu_graphics",
                35.0,
                "The workload is GPU-bound but no online node advertises gpu.cuda; " +
                "register or bring online a GPU node to avoid CPU-side rendering.",
                null));
        }
        else if (needsGpu)
        {
            var bestGpu = gpuNodes.OrderBy(EstimateLatencyMs).First();
            var gain = nonGpuNodes.Count > 0
                ? NoGpuPenaltyMs / nonGpuNodes.Average(n => EstimateLatencyMs(n)) * 100.0
                : 10.0;
            infra.Add(new AdvisorOptimizationItemDto(
                "Pin GPU-bound serving to a GPU node",
                "gpu_graphics",
                Math.Round(gain, 1),
                $"Prefer {bestGpu.DisplayName} for GPU-heavy replicas; nodes without gpu.cuda pay a fixed rendering penalty.",
                null));
        }

        var roundRobinP95 = AverageP95(recentRuns, "RoundRobin");
        var infraAwareP95 = AverageP95(recentRuns, "InfrastructureAware");
        string? routingNote = null;
        if (roundRobinP95 is double rr && infraAwareP95 is double ia)
        {
            if (rr > ia)
            {
                var gain = (rr - ia) / rr * 100.0;
                infra.Add(new AdvisorOptimizationItemDto(
                    "Prefer InfrastructureAware routing",
                    "routing",
                    Math.Round(gain, 1),
                    $"Recent runs show P95 {F(ia)} ms with InfrastructureAware vs {F(rr)} ms with RoundRobin.",
                    null));
                routingNote = $"Recent LOADOUT runs favour InfrastructureAware routing (P95 {F(ia)} ms vs {F(rr)} ms for RoundRobin).";
            }
            else
            {
                routingNote = $"RoundRobin (P95 {F(rr)} ms) is not slower than InfrastructureAware (P95 {F(ia)} ms) in recent runs, so routing is unlikely to be the bottleneck.";
            }
        }

        infra.Add(new AdvisorOptimizationItemDto(
            "Bring the MLOps service online",
            "mlops",
            0.0,
            "Start src/ml/app.py on port 8100 to replace these heuristic estimates with trained-model predictions.",
            null));

        // ---- narrative
        var predictedGain = CombinedGainPercent(factors);
        var gainSummary = projectOptimizations.Count == 0
            ? "No quantified project-side gain: the profile contains no optimization factors (heuristic estimate, ML service offline)."
            : $"Applying the top pipeline fixes could cut latency by roughly {F(predictedGain)}% (analytical estimate, ML service offline).";

        var parts = new List<string>
        {
            $"The ML service is offline, so this answer comes from the built-in analytical advisor{QuestionEcho(question)}."
        };

        if (projectOptimizations.Count > 0)
        {
            var top = projectOptimizations[0];
            parts.Add($"The biggest project-side lever is \"{top.Title}\" (~{F(top.ImpactPercent)}% impact): {top.Action}.");
        }

        if (nodePredictions.Count > 0)
        {
            var best = nodePredictions[0];
            parts.Add($"The fastest estimated placement is {best.NodeId} at about {F(best.PredictedLatencyMs)} ms " +
                      $"across {nodePredictions.Count} online node(s).");
        }
        else
        {
            parts.Add("No online nodes were found, so placement latency cannot be estimated.");
        }

        var topInfra = infra.FirstOrDefault(i => i.Category != "mlops");
        if (topInfra is not null)
            parts.Add($"On the infrastructure side: {topInfra.Title.ToLowerInvariant()} - {topInfra.Action}");

        if (routingNote is not null)
            parts.Add(routingNote);

        return new AdvisorChatResponse(
            SourceName,
            ChampionLabel,
            string.Join(" ", parts),
            gainSummary,
            suggestedWhatIf,
            new List<MlFeatureImportanceDto>(),
            nodePredictions,
            projectOptimizations,
            infra);
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsStatus(NodeSummaryDto n, string status) =>
        string.Equals(n.Status, status, StringComparison.OrdinalIgnoreCase);

    private static bool HasGpu(NodeSummaryDto n) =>
        n.Capabilities?.Any(c => string.Equals(c.Key, GpuCapabilityKey, StringComparison.OrdinalIgnoreCase)) ?? false;

    private static double EstimateLatencyMs(NodeSummaryDto n)
    {
        var cpu = n.LatestCpuPercent ?? 20.0;
        var rtt = n.LastRttMs ?? 5.0;
        return BaseLatencyMs + cpu * 0.45 + rtt * 1.4 + (HasGpu(n) ? 0.0 : NoGpuPenaltyMs);
    }

    private static string? WhatIfFor(string? category) =>
        category?.Trim().ToLowerInvariant() switch
        {
            "gpu_graphics" => "compress-3d",
            "ai_ml" => "quantize-model",
            "media_bandwidth" => "optimize-media",
            _ => null
        };

    private static double? AverageP95(List<ExperimentRunDto> runs, string routingStrategy)
    {
        var values = runs
            .Where(r => r.RoutingStrategy is not null &&
                        r.RoutingStrategy.Contains(routingStrategy, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Metrics?.P95LatencyMs)
            .Where(v => v.HasValue && v.Value > 0)
            .Select(v => v!.Value)
            .ToList();
        return values.Count == 0 ? null : values.Average();
    }

    /// <summary>Compounds the top three reductions: 1 - prod(1 - r_i).</summary>
    private static double CombinedGainPercent(IEnumerable<OptimizationFactorDto> factors)
    {
        var remaining = 1.0;
        foreach (var r in factors
                     .Select(f => Math.Clamp(Convert.ToDouble(f.EstimatedLatencyReductionPercent), 0.0, 95.0))
                     .Where(v => v > 0)
                     .OrderByDescending(v => v)
                     .Take(3))
            remaining *= 1.0 - r / 100.0;
        return Math.Round((1.0 - remaining) * 100.0, 1);
    }

    private static string QuestionEcho(string question)
    {
        if (string.IsNullOrWhiteSpace(question)) return string.Empty;
        var q = question.Trim();
        if (q.Length > 100) q = q[..100] + "...";
        return $" (re: \"{q}\")";
    }

    private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
