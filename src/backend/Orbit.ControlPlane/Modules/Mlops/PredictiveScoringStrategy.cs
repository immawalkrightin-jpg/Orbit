using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Mlops;

/// <summary>
/// Scores candidates by the ML-predicted latency (lower latency => higher score).
/// When the ML service is offline, slow (300 ms budget) or returns garbage, the candidate is
/// scored by <see cref="ResourceAwareStrategy"/> instead so scheduling never blocks or fails.
/// </summary>
public sealed class PredictiveScoringStrategy(
    IMlLatencyPredictor predictor,
    ResourceAwareStrategy? fallback = null) : ISchedulingStrategy
{
    public const string StrategyName = "Predictive";

    private readonly ResourceAwareStrategy _fallback = fallback ?? new ResourceAwareStrategy();

    public string Name => StrategyName;

    public (double Score, Dictionary<string, double> Breakdown) Score(WorkloadSpec spec, NodeCapacitySnapshot candidate)
    {
        var predictedMs = predictor.TryPredictLatencyMs(spec, candidate);

        if (predictedMs is double ms && double.IsFinite(ms) && ms > 0)
        {
            var score = Math.Round(1000.0 / (10.0 + ms), 2);
            return (score, new Dictionary<string, double>
            {
                ["predictedLatencyMs"] = Math.Round(ms, 2),
                ["mlScore"] = score,
                ["fallbackToResourceAware"] = 0
            });
        }

        var (fbScore, fbBreakdown) = _fallback.Score(spec, candidate);
        var breakdown = new Dictionary<string, double>(fbBreakdown)
        {
            ["fallbackToResourceAware"] = 1
        };
        return (fbScore, breakdown);
    }
}
