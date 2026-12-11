namespace Orbit.Domain.Experiments;

public sealed record NodeShare(string NodeId, long Requests, long Errors, double? AvgLatencyMs);

public sealed record ComputedExperimentMetrics(
    long TotalRequests,
    long SucceededRequests,
    long FailedRequests,
    double ErrorRatePercent,
    double AchievedRps,
    double? AvgLatencyMs,
    double? P50LatencyMs,
    double? P95LatencyMs,
    double? P99LatencyMs,
    double? NodeImbalanceStdDev,
    List<NodeShare> NodeBreakdown);

/// <summary>Pure, side-effect-free aggregation of raw experiment samples.</summary>
public static class ExperimentMetricsCalculator
{
    public static ComputedExperimentMetrics Compute(IReadOnlyList<ExperimentSample> samples, double elapsedSeconds)
    {
        if (samples.Count == 0)
            return new ComputedExperimentMetrics(0, 0, 0, 0.0, 0.0, null, null, null, null, null, []);

        long total = samples.Count;
        long succeeded = 0;
        var latencies = new double[samples.Count];
        double latencySum = 0;

        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.Succeeded) succeeded++;
            latencies[i] = s.LatencyMs;
            latencySum += s.LatencyMs;
        }

        var failed = total - succeeded;
        Array.Sort(latencies);

        var errorRate = Math.Round((double)failed / total * 100.0, 2);
        var achievedRps = elapsedSeconds > 0 ? Math.Round(total / elapsedSeconds, 2) : 0.0;

        var breakdown = samples
            .Where(s => !string.IsNullOrEmpty(s.NodeId))
            .GroupBy(s => s.NodeId!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new NodeShare(
                g.Key,
                g.LongCount(),
                g.LongCount(x => !x.Succeeded),
                Math.Round(g.Average(x => x.LatencyMs), 2)))
            .ToList();

        return new ComputedExperimentMetrics(
            total,
            succeeded,
            failed,
            errorRate,
            achievedRps,
            Math.Round(latencySum / total, 2),
            Math.Round(NearestRank(latencies, 50), 2),
            Math.Round(NearestRank(latencies, 95), 2),
            Math.Round(NearestRank(latencies, 99), 2),
            ImbalanceStdDev(breakdown),
            breakdown);
    }

    // Nearest-rank percentile over an ascending-sorted array.
    private static double NearestRank(double[] sortedAscending, int percentile)
    {
        var n = sortedAscending.Length;
        var rank = (int)Math.Ceiling(percentile * (double)n / 100.0);
        rank = Math.Clamp(rank, 1, n);
        return sortedAscending[rank - 1];
    }

    private static double? ImbalanceStdDev(List<NodeShare> breakdown)
    {
        if (breakdown.Count == 0) return null;
        if (breakdown.Count == 1) return 0.0;

        double routedTotal = breakdown.Sum(b => b.Requests);
        if (routedTotal <= 0) return null;

        var shares = breakdown.Select(b => b.Requests / routedTotal * 100.0).ToList();
        var mean = shares.Average();
        var variance = shares.Sum(s => (s - mean) * (s - mean)) / shares.Count;
        return Math.Round(Math.Sqrt(variance), 2);
    }
}
