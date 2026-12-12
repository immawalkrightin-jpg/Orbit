using Orbit.Contracts.Workloads;

namespace Orbit.Contracts.Profiler;

public record AnalyzeProjectRequest(
    string SourceType, // "github" | "local" | "preset"
    string Target,
    string? CustomName = null);

public record OptimizationFactorDto(
    string Factor,
    string Category, // "gpu_graphics" | "ai_ml" | "media_bandwidth" | "memory_data" | "compute_runtime"
    double ImpactPercent,
    string Severity, // "Critical" | "High" | "Medium" | "Low"
    string Evidence,
    string RecommendedPipelineFix,
    double EstimatedLatencyReductionPercent);

public record ComputationalProfileDto(
    string ProfileId,
    string ProjectName,
    string SourceType,
    string SourceTarget,
    int FilesScanned,
    double TotalAssetMb,
    List<string> DetectedStack,
    int RecommendedMinCpuCores,
    long RecommendedMinRamMb,
    long RecommendedMinVramMb,
    bool RequiresGpu,
    bool ExclusiveGpu,
    List<string> RequiredCapabilities,
    double BaseLatencyMs,
    double CpuCostMsPerRequest,
    double PayloadKbPerRequest,
    double RamPerConcurrentUserMb,
    double ScalingExponent,
    string ScalingClass, // "Linear" | "Superlinear" | "Exponential"
    double EstimatedMaxRpsSingleNode,
    List<OptimizationFactorDto> OptimizationFactors,
    CreateWorkloadRequest SuggestedWorkload);

public record EscalationTierDto(
    double ScaleMultiplier,
    int TargetRps,
    int ConcurrentUsers,
    double PredictedCpuPercent,
    double PredictedRamPercent,
    double PredictedGpuPercent,
    double PredictedBandwidthPercent,
    double PredictedP50Ms,
    double PredictedP95Ms,
    double PredictedP99Ms,
    double PredictedErrorRatePercent,
    string PrimaryBottleneck, // "None" | "CPU" | "RAM" | "GPU / VRAM" | "Network Payload"
    string Status); // "Healthy" | "Degraded" | "Saturated"

public record EscalateSimulationRequest(
    ComputationalProfileDto Profile,
    List<int>? RpsTiers = null,
    string? OptimizationSimulation = null); // "none" | "compress-3d" | "quantize-model" | "optimize-media" | "add-gpu-node"

public record EscalationReportDto(
    string ProjectName,
    string OptimizationApplied,
    int EligibleNodeCount,
    List<string> EligibleNodeIds,
    int? BreakingPointRps,
    string DominantBottleneck,
    string Summary,
    List<EscalationTierDto> Tiers);

public record ProfilerPresetSummaryDto(
    string Id,
    string Name,
    string Description,
    List<string> Highlights);
