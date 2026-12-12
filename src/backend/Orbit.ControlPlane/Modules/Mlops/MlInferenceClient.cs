using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Orbit.Contracts.Loadout;
using Orbit.Contracts.Mlops;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Profiler;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Mlops;

public sealed class MlopsOptions
{
    public const string SectionName = "Mlops";

    public string ServiceUrl { get; set; } = "http://127.0.0.1:8100";
    public int PredictTimeoutMs { get; set; } = 300;
    public int AdvisorTimeoutMs { get; set; } = 3000;
}

/// <summary>
/// Synchronous latency prediction used by the scheduler. Returns null when no prediction
/// is available (service offline, timeout, malformed response) so callers can fall back.
/// </summary>
public interface IMlLatencyPredictor
{
    double? TryPredictLatencyMs(WorkloadSpec spec, NodeCapacitySnapshot candidate);
}

public sealed class MlInferenceClient : IMlLatencyPredictor
{
    private const string OfflineMessage =
        "MLOps Python service is offline. Start src/ml/app.py on port 8100 for live ML predictions and MLflow metrics.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MlopsOptions _options;
    private readonly ILogger<MlInferenceClient> _logger;
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public MlInferenceClient(
        IOptions<MlopsOptions> options,
        ILogger<MlInferenceClient> logger,
        HttpClient? httpClient = null)
    {
        _options = options.Value;
        _logger = logger;
        // No short HttpClient.Timeout: each call owns a CancellationTokenSource so its timeout is exact.
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _baseUrl = (string.IsNullOrWhiteSpace(_options.ServiceUrl) ? "http://127.0.0.1:8100" : _options.ServiceUrl)
            .Trim()
            .TrimEnd('/');
    }

    // ---------------------------------------------------------------- scheduler hot path

    public double? TryPredictLatencyMs(WorkloadSpec spec, NodeCapacitySnapshot candidate)
    {
        try
        {
            var node = candidate.Node;

            var cpu = Math.Clamp(node.LatestCpuPercent ?? 20.0, 0, 100);
            var ram = node.TotalRamMb > 0
                ? Math.Clamp((node.LatestUsedRamMb ?? candidate.ReservedRamMb) * 100.0 / node.TotalRamMb, 0, 100)
                : 25.0;
            var rtt = Math.Max(0.1, node.LastRttMs ?? 5.0);
            var hasGpu = node.Capabilities?.Any(c => c.Key.Equals("gpu.cuda", StringComparison.OrdinalIgnoreCase)) ?? false;
            var assetPressure = Math.Clamp(
                15.0 + spec.MinCpuCores * 8.0 + (spec.MinRamMb / 256.0) * 6.0 + (spec.ExclusiveGpu ? 25.0 : 0.0),
                10.0, 95.0);

            var body = new
            {
                workload_name = spec.Name,
                target_rps = 50.0,
                concurrency = 16,
                asset_pressure = assetPressure,
                strategy = "Predictive",
                candidates = new[]
                {
                    new
                    {
                        node_id = node.NodeId,
                        node_cpu_percent = cpu,
                        node_ram_utilization = ram,
                        node_rtt_ms = rtt,
                        has_gpu = hasGpu
                    }
                }
            };

            var timeoutMs = Math.Clamp(_options.PredictTimeoutMs, 50, 5000);

            return Task.Run<double?>(async () =>
            {
                using var doc = await SendJsonAsync(
                    HttpMethod.Post, "/predict/latency", body, timeoutMs, CancellationToken.None).ConfigureAwait(false);

                var predictions = Prop(doc.RootElement, "predictions");
                if (predictions is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
                    return null;

                var first = array[0];
                var ms = Dbl(first, "predicted_latency_ms");
                return double.IsFinite(ms) && ms > 0 ? ms : null;
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "ML latency prediction unavailable for node {NodeId}; using fallback.", candidate.Node.NodeId);
            return null;
        }
    }

    // ---------------------------------------------------------------- status / model info

    public async Task<MlopsStatusDto> GetStatusAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await SendJsonAsync(HttpMethod.Get, "/health", null, 1500, ct).ConfigureAwait(false);
            var r = doc.RootElement;
            return new MlopsStatusDto(
                true,
                _baseUrl,
                Str(r, "status") ?? "Unknown",
                Bool(r, "model_loaded"),
                Str(r, "champion_model"),
                Str(r, "trained_at_utc"),
                Str(r, "data_source"),
                Int(r, "sample_count"),
                null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new MlopsStatusDto(false, _baseUrl, "Offline", false, null, null, null, 0, ex.Message);
        }
    }

    public async Task<MlModelInfoDto> GetModelInfoAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await SendJsonAsync(HttpMethod.Get, "/model-info", null, 2000, ct).ConfigureAwait(false);
            return MapModelInfo(doc.RootElement);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "MLOps /model-info unavailable.");
            return OfflineModelInfo();
        }
    }

    public async Task<MlModelInfoDto?> RetrainAsync(string? dbPath, CancellationToken ct)
    {
        try
        {
            using var doc = await SendJsonAsync(
                HttpMethod.Post, "/retrain", new { db_path = dbPath }, 15000, ct).ConfigureAwait(false);

            var root = doc.RootElement;
            // Tolerate both a bare manifest and a { manifest: {...} } wrapper.
            if (Prop(root, "manifest") is { ValueKind: JsonValueKind.Object } wrapped)
                root = wrapped;
            return MapModelInfo(root);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "MLOps /retrain unavailable.");
            return null;
        }
    }

    // ---------------------------------------------------------------- advisor

    public async Task<AdvisorChatResponse?> TryAdviseAsync(
        string question,
        List<NodeSummaryDto> nodes,
        ComputationalProfileDto? profile,
        List<ExperimentRunDto> recentRuns,
        CancellationToken ct)
    {
        try
        {
            var body = new
            {
                question,
                nodes,
                profile,
                recent_runs = recentRuns.Select(run => new
                {
                    name = run.Name,
                    workloadName = run.WorkloadName,
                    routingStrategy = run.RoutingStrategy,
                    status = run.Status,
                    p95LatencyMs = run.Metrics?.P95LatencyMs,
                    errorRatePercent = run.Metrics?.ErrorRatePercent,
                    achievedRps = run.Metrics?.AchievedRps
                }).ToList()
            };

            var timeoutMs = Math.Clamp(_options.AdvisorTimeoutMs, 200, 30000);
            using var doc = await SendJsonAsync(HttpMethod.Post, "/advise", body, timeoutMs, ct).ConfigureAwait(false);
            var r = doc.RootElement;

            var answer = Str(r, "answer");
            if (string.IsNullOrWhiteSpace(answer)) return null;

            return new AdvisorChatResponse(
                Str(r, "source") ?? "mlops-service",
                Str(r, "champion_model") ?? "unknown",
                answer,
                Str(r, "predicted_gain_summary") ?? string.Empty,
                Str(r, "suggested_whatif"),
                Arr(r, "top_ml_drivers", MapFeature),
                Arr(r, "node_predictions", e => new AdvisorNodePredictionDto(
                    Str(e, "node_id", "nodeId") ?? string.Empty,
                    Dbl(e, "predicted_latency_ms", "predictedLatencyMs"))),
                Arr(r, "project_optimizations", MapOptimization),
                Arr(r, "infra_optimizations", MapOptimization));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "MLOps /advise unavailable; analytical fallback will be used.");
            return null;
        }
    }

    // ---------------------------------------------------------------- transport

    private async Task<JsonDocument> SendJsonAsync(
        HttpMethod method, string path, object? body, int timeoutMs, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));

        using var request = new HttpRequestMessage(method, _baseUrl + path);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        return JsonDocument.Parse(text);
    }

    // ---------------------------------------------------------------- mapping

    private static MlModelInfoDto OfflineModelInfo() =>
        new(false, null, null, 0, 0, 0, 0, null, null, false, null, [], [], OfflineMessage);

    private static MlModelInfoDto MapModelInfo(JsonElement r) =>
        new(
            true,
            Str(r, "trained_at_utc"),
            Str(r, "data_source"),
            Int(r, "sample_count"),
            Int(r, "train_rows"),
            Int(r, "test_rows"),
            Int(r, "experiment_count"),
            Str(r, "split_strategy"),
            Str(r, "mlflow_experiment"),
            Bool(r, "mlflow_logged"),
            Str(r, "champion_model"),
            Arr(r, "models", e => new MlModelMetricDto(
                Str(e, "name") ?? string.Empty,
                Dbl(e, "mae"),
                Dbl(e, "rmse"),
                Dbl(e, "r2"),
                Bool(e, "is_champion", "isChampion"))),
            Arr(r, "feature_importances", MapFeature),
            null);

    private static MlFeatureImportanceDto MapFeature(JsonElement e) =>
        new(
            Str(e, "feature") ?? string.Empty,
            Str(e, "label") ?? string.Empty,
            Str(e, "category") ?? string.Empty,
            Dbl(e, "importance_percent", "importancePercent"));

    private static AdvisorOptimizationItemDto MapOptimization(JsonElement e) =>
        new(
            Str(e, "title") ?? string.Empty,
            Str(e, "category") ?? string.Empty,
            Dbl(e, "impact_percent", "impactPercent"),
            Str(e, "action") ?? string.Empty,
            Str(e, "whatif_key", "whatIfKey"));

    private static JsonElement? Prop(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
            if (el.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
                return value;
        return null;
    }

    private static string? Str(JsonElement el, params string[] names) =>
        Prop(el, names) is { } v ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;

    private static double Dbl(JsonElement el, params string[] names) =>
        Prop(el, names) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) ? d : 0.0;

    private static int Int(JsonElement el, params string[] names) =>
        Prop(el, names) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) ? (int)Math.Round(d) : 0;

    private static bool Bool(JsonElement el, params string[] names) =>
        Prop(el, names) is { } v && v.ValueKind == JsonValueKind.True;

    private static List<T> Arr<T>(JsonElement el, string name, Func<JsonElement, T> map)
    {
        var result = new List<T>();
        if (Prop(el, name) is { ValueKind: JsonValueKind.Array } array)
            foreach (var item in array.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object)
                    result.Add(map(item));
        return result;
    }
}
