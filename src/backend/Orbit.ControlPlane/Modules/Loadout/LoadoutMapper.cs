using System.Text.Json;
using Orbit.Contracts.Loadout;
using Orbit.Domain.Experiments;

namespace Orbit.ControlPlane.Modules.Loadout;

public static class LoadoutMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ExperimentRunDto ToDto(ExperimentRun run)
    {
        var breakdown = ParseBreakdown(run.NodeBreakdownJson);

        var metrics = new ExperimentSummaryMetricsDto(
            run.TotalRequests,
            run.SucceededRequests,
            run.FailedRequests,
            run.ErrorRatePercent,
            run.AchievedRps,
            run.AvgLatencyMs,
            run.P50LatencyMs,
            run.P95LatencyMs,
            run.P99LatencyMs,
            run.NodeImbalanceStdDev,
            breakdown);

        return new ExperimentRunDto(
            run.ExperimentId,
            run.Name,
            run.WorkloadId,
            run.WorkloadName,
            run.SchedulingStrategy,
            run.RoutingStrategy,
            run.TargetRps,
            run.Concurrency,
            run.DurationSeconds,
            run.RampUpSeconds,
            run.RequestPath,
            run.InjectFaultAtSecond,
            run.FaultInjected,
            run.Status.ToString(),
            run.Message,
            run.StartedAtUtc,
            run.CompletedAtUtc,
            metrics);
    }

    public static void ApplyMetrics(ExperimentRun run, ComputedExperimentMetrics metrics)
    {
        run.TotalRequests = metrics.TotalRequests;
        run.SucceededRequests = metrics.SucceededRequests;
        run.FailedRequests = metrics.FailedRequests;
        run.ErrorRatePercent = metrics.ErrorRatePercent;
        run.AchievedRps = metrics.AchievedRps;
        run.AvgLatencyMs = metrics.AvgLatencyMs;
        run.P50LatencyMs = metrics.P50LatencyMs;
        run.P95LatencyMs = metrics.P95LatencyMs;
        run.P99LatencyMs = metrics.P99LatencyMs;
        run.NodeImbalanceStdDev = metrics.NodeImbalanceStdDev;

        var shares = metrics.NodeBreakdown
            .Select(n => new NodeShareDto(n.NodeId, n.Requests, n.Errors, n.AvgLatencyMs))
            .ToList();
        run.NodeBreakdownJson = JsonSerializer.Serialize(shares, JsonOptions);
    }

    private static List<NodeShareDto> ParseBreakdown(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<NodeShareDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
