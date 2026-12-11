using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Orbit.Contracts.Routing;
using Orbit.ControlPlane.Hubs;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Routing;

public sealed class TrafficRouterService : IDisposable
{
    private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "TE", "Trailer", "Trailers", "Transfer-Encoding", "Upgrade", "Host"
    };

    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultBroadcastInterval = TimeSpan.FromMilliseconds(250);

    private sealed record RouteContext(WorkloadSpec Workload, string Strategy, List<RoutingCandidate> Candidates);

    // Stage 5: lightweight per-instance accumulator drained into TrafficPulseDto events.
    private sealed class PulseBucket(string workloadId, string workloadName, string nodeId, string instanceId)
    {
        public readonly object Gate = new();
        public string WorkloadId { get; } = workloadId;
        public string WorkloadName { get; set; } = workloadName;
        public string NodeId { get; } = nodeId;
        public string InstanceId { get; } = instanceId;
        public string Strategy { get; set; } = string.Empty;
        public int RequestCount;
        public int ErrorCount;
        public int RetryCount;
        public double TotalLatencyMs;
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TrafficRouterSelector _selector;
    private readonly InstanceCircuitBreaker _circuitBreaker;
    private readonly InstanceMetricsTracker _metrics;
    private readonly IRealtimeBroadcaster _broadcaster;
    private readonly ILogger<TrafficRouterService> _logger;
    private readonly HttpClient _http;
    private readonly TimeSpan _broadcastInterval;
    private readonly long _broadcastIntervalTicks;
    private readonly ConcurrentDictionary<string, long> _lastBroadcast = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PulseBucket> _pulses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _pendingPulseFlush = new(StringComparer.Ordinal);

    public TrafficRouterService(
        IServiceScopeFactory scopeFactory,
        TrafficRouterSelector selector,
        InstanceCircuitBreaker circuitBreaker,
        InstanceMetricsTracker metrics,
        IRealtimeBroadcaster broadcaster,
        ILogger<TrafficRouterService> logger,
        HttpMessageHandler? handler = null,
        TimeSpan? broadcastInterval = null)
    {
        _scopeFactory = scopeFactory;
        _selector = selector;
        _circuitBreaker = circuitBreaker;
        _metrics = metrics;
        _broadcaster = broadcaster;
        _logger = logger;
        _broadcastInterval = broadcastInterval ?? DefaultBroadcastInterval;
        _broadcastIntervalTicks = Math.Max(1L, (long)(Stopwatch.Frequency * _broadcastInterval.TotalSeconds));

        handler ??= new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 64,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        };

        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task RouteAsync(HttpContext httpContext, string workloadName, string? downstreamPath, CancellationToken ct)
    {
        var route = await LoadRouteContextAsync(workloadName, ct);
        if (route is null)
        {
            await WriteJsonAsync(httpContext, StatusCodes.Status404NotFound,
                new { error = $"Workload '{workloadName}' not found." }, ct);
            return;
        }

        var workload = route.Workload;
        var candidates = route.Candidates;
        if (candidates.Count == 0)
        {
            await WriteJsonAsync(httpContext, StatusCodes.Status503ServiceUnavailable,
                new { error = $"No healthy running instances available for workload '{workload.Name}'." }, ct);
            return;
        }

        var request = httpContext.Request;
        var method = request.Method;
        var isIdempotent = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

        byte[]? body = null;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > 0) body = buffer.ToArray();
        }

        var path = downstreamPath?.TrimStart('/') ?? string.Empty;
        var maxUpstreamAttempts = isIdempotent ? 2 : 1;
        var triedIds = new HashSet<string>(StringComparer.Ordinal);
        var resolvedStrategy = route.Strategy;
        var retries = 0;
        var attemptsUsed = 0;

        while (attemptsUsed < maxUpstreamAttempts)
        {
            var remaining = candidates.Where(c => !triedIds.Contains(c.InstanceId)).ToList();
            var selection = _selector.Select(workload.WorkloadId, route.Strategy, remaining);
            resolvedStrategy = selection.StrategyName;
            var selected = selection.Selected;
            if (selected is null) break;

            triedIds.Add(selected.InstanceId);

            var wasHalfOpen = _circuitBreaker.GetState(selected.InstanceId) == CircuitState.HalfOpen;
            if (!_circuitBreaker.TryAcquirePermission(selected.InstanceId)) continue;

            using var inFlight = _metrics.BeginRequest(selected.InstanceId);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(AttemptTimeout);

            var uri = new Uri($"http://{selected.Host}:{selected.Port}/{path}{request.QueryString}");
            using var upstreamRequest = CreateUpstreamRequest(request, method, uri, body);

            attemptsUsed++;
            var stopwatch = Stopwatch.StartNew();
            HttpResponseMessage? upstream = null;
            var sendFailed = false;

            try
            {
                upstream = await _http.SendAsync(upstreamRequest, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (wasHalfOpen) _circuitBreaker.RecordFailure(selected.InstanceId);
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                sendFailed = true;
                _logger.LogDebug(ex, "Upstream attempt to {InstanceId} failed.", selected.InstanceId);
            }

            var elapsedMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);

            if (sendFailed || upstream is null)
            {
                _circuitBreaker.RecordFailure(selected.InstanceId);
                _metrics.RecordRequest(selected.InstanceId, elapsedMs, false);

                if (isIdempotent && attemptsUsed < maxUpstreamAttempts && HasUntried(candidates, triedIds))
                {
                    retries++;
                    continue;
                }

                SetDiagnosticHeaders(httpContext.Response, selected, resolvedStrategy, elapsedMs, retries);
                RecordTrafficPulse(workload, selected, resolvedStrategy, elapsedMs, isError: true, retries);
                TriggerBroadcast(workload.WorkloadId);
                await WriteJsonAsync(httpContext, StatusCodes.Status502BadGateway, new
                {
                    error = "Upstream request failed.",
                    targetNode = selected.NodeId,
                    instanceId = selected.InstanceId
                }, ct);
                return;
            }

            var statusCode = (int)upstream.StatusCode;

            if (statusCode >= 500)
            {
                _circuitBreaker.RecordFailure(selected.InstanceId);
                _metrics.RecordRequest(selected.InstanceId, elapsedMs, false);

                var retryable = isIdempotent
                    && (statusCode is 502 or 503 or 504)
                    && attemptsUsed < maxUpstreamAttempts
                    && HasUntried(candidates, triedIds);

                if (retryable)
                {
                    upstream.Dispose();
                    retries++;
                    continue;
                }
            }
            else
            {
                _circuitBreaker.RecordSuccess(selected.InstanceId);
                _metrics.RecordRequest(selected.InstanceId, elapsedMs, true);
            }

            RecordTrafficPulse(workload, selected, resolvedStrategy, elapsedMs, isError: statusCode >= 500, retries);

            using (upstream)
            {
                await ForwardAsync(httpContext, upstream, selected, resolvedStrategy, elapsedMs, retries, ct);
            }

            TriggerBroadcast(workload.WorkloadId);
            return;
        }

        TriggerBroadcast(workload.WorkloadId);
        await WriteJsonAsync(httpContext, StatusCodes.Status503ServiceUnavailable,
            new { error = $"No upstream instance could serve the request for workload '{workload.Name}'." }, ct);
    }

    public async Task<List<RoutingSnapshotDto>> BuildRoutingSnapshotsAsync(string? workloadId, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var workloads = scope.ServiceProvider.GetRequiredService<IWorkloadRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IRoutingPolicyRepository>();

        var all = await workloads.GetAllWorkloadsAsync(ct);
        var selected = all
            .Where(w => workloadId is null || string.Equals(w.WorkloadId, workloadId, StringComparison.Ordinal))
            .ToList();
        if (selected.Count == 0) return new List<RoutingSnapshotDto>();

        var deployments = await workloads.GetDeploymentsAsync(null, ct);
        var policyMap = (await policies.GetAllPoliciesAsync(ct)).ToDictionary(p => p.WorkloadId, StringComparer.Ordinal);

        var result = new List<RoutingSnapshotDto>();
        foreach (var workload in selected)
        {
            var strategy = policyMap.TryGetValue(workload.WorkloadId, out var policy)
                ? policy.Strategy
                : TrafficRouterSelector.DefaultStrategyName;

            var instances = deployments
                .Where(d => d.Status == DeploymentStatus.Running
                    && string.Equals(d.WorkloadId, workload.WorkloadId, StringComparison.Ordinal))
                .OrderBy(d => d.InstanceId, StringComparer.Ordinal)
                .Select(ToStats)
                .ToList();

            result.Add(new RoutingSnapshotDto(workload.WorkloadId, workload.Name, strategy, instances));
        }

        return result;
    }

    public void Dispose() => _http.Dispose();

    private async Task<RouteContext?> LoadRouteContextAsync(string workloadName, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var workloads = services.GetRequiredService<IWorkloadRepository>();

        var all = await workloads.GetAllWorkloadsAsync(ct);
        var workload = all.FirstOrDefault(w => string.Equals(w.Name, workloadName, StringComparison.OrdinalIgnoreCase));
        if (workload is null) return null;

        var deployments = await workloads.GetDeploymentsAsync(workload.WorkloadId, ct);
        var policy = await services.GetRequiredService<IRoutingPolicyRepository>().GetPolicyAsync(workload.WorkloadId, ct);
        var nodes = await services.GetRequiredService<INodeRepository>().GetAllNodesAsync(ct);
        var cpuByNode = nodes.ToDictionary(n => n.NodeId, n => (double?)n.LatestCpuPercent, StringComparer.Ordinal);

        var strategy = string.IsNullOrWhiteSpace(policy?.Strategy)
            ? TrafficRouterSelector.DefaultStrategyName
            : policy!.Strategy;

        var candidates = new List<RoutingCandidate>();
        foreach (var instance in deployments)
        {
            if (instance.Status != DeploymentStatus.Running) continue;
            if (string.IsNullOrWhiteSpace(instance.Host)) continue;
            if (instance.Port is not int port || port <= 0) continue;

            var snapshot = _metrics.GetSnapshot(instance.InstanceId);
            var state = _circuitBreaker.GetState(instance.InstanceId);
            if (!snapshot.IsHealthProbePassing || state == CircuitState.Open) continue;

            cpuByNode.TryGetValue(instance.NodeId, out var cpu);
            candidates.Add(new RoutingCandidate(
                instance.InstanceId,
                instance.WorkloadId,
                instance.NodeId,
                instance.Host!,
                port,
                snapshot.ActiveConnections,
                snapshot.EwmaLatencyMs,
                cpu,
                state,
                snapshot.IsHealthProbePassing));
        }

        return new RouteContext(workload, strategy, candidates);
    }

    private InstanceRoutingStatsDto ToStats(DeploymentInstance instance)
    {
        var snapshot = _metrics.GetSnapshot(instance.InstanceId);
        var endpoint = string.IsNullOrWhiteSpace(instance.Host) ? string.Empty : $"{instance.Host}:{instance.Port}";

        return new InstanceRoutingStatsDto(
            instance.InstanceId,
            instance.WorkloadId,
            instance.NodeId,
            endpoint,
            _circuitBreaker.GetState(instance.InstanceId).ToString(),
            snapshot.IsHealthProbePassing,
            snapshot.ActiveConnections,
            snapshot.TotalRequests,
            snapshot.TotalErrors,
            snapshot.EwmaLatencyMs,
            snapshot.P50LatencyMs,
            snapshot.P95LatencyMs,
            snapshot.LastProbedUtc);
    }

    private static bool HasUntried(List<RoutingCandidate> candidates, HashSet<string> triedIds) =>
        candidates.Any(c => !triedIds.Contains(c.InstanceId));

    private static HttpRequestMessage CreateUpstreamRequest(HttpRequest request, string method, Uri uri, byte[]? body)
    {
        var message = new HttpRequestMessage(new HttpMethod(method), uri);
        if (body is not null) message.Content = new ByteArrayContent(body);

        foreach (var header in request.Headers)
        {
            if (HopByHopHeaders.Contains(header.Key)) continue;
            if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;

            var values = header.Value.ToArray();
            if (!message.Headers.TryAddWithoutValidation(header.Key, values))
                message.Content?.Headers.TryAddWithoutValidation(header.Key, values);
        }

        return message;
    }

    private static async Task ForwardAsync(
        HttpContext httpContext,
        HttpResponseMessage upstream,
        RoutingCandidate selected,
        string strategy,
        double elapsedMs,
        int retries,
        CancellationToken ct)
    {
        var response = httpContext.Response;
        response.StatusCode = (int)upstream.StatusCode;

        foreach (var header in upstream.Headers)
        {
            if (HopByHopHeaders.Contains(header.Key)) continue;
            response.Headers[header.Key] = header.Value.ToArray();
        }

        foreach (var header in upstream.Content.Headers)
        {
            if (HopByHopHeaders.Contains(header.Key)) continue;
            response.Headers[header.Key] = header.Value.ToArray();
        }

        SetDiagnosticHeaders(response, selected, strategy, elapsedMs, retries);

        await using var stream = await upstream.Content.ReadAsStreamAsync(ct);
        await stream.CopyToAsync(response.Body, ct);
    }

    private static void SetDiagnosticHeaders(
        HttpResponse response, RoutingCandidate selected, string strategy, double elapsedMs, int retries)
    {
        response.Headers["X-Orbit-Target-Node"] = selected.NodeId;
        response.Headers["X-Orbit-Instance-Id"] = selected.InstanceId;
        response.Headers["X-Orbit-Strategy"] = strategy;
        response.Headers["X-Orbit-Upstream-Ms"] = elapsedMs.ToString("0.00", CultureInfo.InvariantCulture);
        response.Headers["X-Orbit-Retries"] = retries.ToString(CultureInfo.InvariantCulture);
    }

    private static async Task WriteJsonAsync(HttpContext httpContext, int statusCode, object body, CancellationToken ct)
    {
        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(body, ct);
    }

    private void TriggerBroadcast(string workloadId)
    {
        if (ShouldBroadcast(workloadId))
        {
            _ = Task.Run(() => BroadcastAsync(workloadId));
            return;
        }

        // Throttled: schedule at most one trailing flush so the last burst of pulses is never lost.
        if (_pendingPulseFlush.TryAdd(workloadId, 0))
            _ = Task.Run(() => TrailingFlushAsync(workloadId));
    }

    private async Task TrailingFlushAsync(string workloadId)
    {
        try
        {
            await Task.Delay(_broadcastInterval);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Trailing pulse flush delay failed for workload {WorkloadId}.", workloadId);
        }
        finally
        {
            _pendingPulseFlush.TryRemove(workloadId, out _);
        }

        await FlushPulsesAsync(workloadId);
    }

    private void RecordTrafficPulse(
        WorkloadSpec workload, RoutingCandidate selected, string strategy, double elapsedMs, bool isError, int retries)
    {
        var bucket = _pulses.GetOrAdd(
            selected.InstanceId,
            _ => new PulseBucket(workload.WorkloadId, workload.Name, selected.NodeId, selected.InstanceId));

        lock (bucket.Gate)
        {
            bucket.Strategy = strategy;
            bucket.WorkloadName = workload.Name;
            bucket.RequestCount++;
            if (isError) bucket.ErrorCount++;
            bucket.RetryCount += retries;
            bucket.TotalLatencyMs += elapsedMs;
        }
    }

    private async Task FlushPulsesAsync(string workloadId)
    {
        try
        {
            var drained = new List<TrafficPulseDto>();
            var capturedAt = DateTimeOffset.UtcNow;

            foreach (var bucket in _pulses.Values)
            {
                if (!string.Equals(bucket.WorkloadId, workloadId, StringComparison.Ordinal)) continue;

                lock (bucket.Gate)
                {
                    if (bucket.RequestCount <= 0) continue;

                    drained.Add(new TrafficPulseDto(
                        bucket.WorkloadId,
                        bucket.WorkloadName,
                        bucket.NodeId,
                        bucket.InstanceId,
                        bucket.Strategy,
                        bucket.RequestCount,
                        bucket.ErrorCount,
                        bucket.RetryCount,
                        Math.Round(bucket.TotalLatencyMs / bucket.RequestCount, 2),
                        capturedAt));

                    bucket.RequestCount = 0;
                    bucket.ErrorCount = 0;
                    bucket.RetryCount = 0;
                    bucket.TotalLatencyMs = 0;
                }
            }

            foreach (var pulse in drained)
                await _broadcaster.BroadcastTrafficPulseAsync(pulse);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Traffic pulse flush failed for workload {WorkloadId}.", workloadId);
        }
    }

    private bool ShouldBroadcast(string workloadId)
    {
        var now = Stopwatch.GetTimestamp();
        while (true)
        {
            if (!_lastBroadcast.TryGetValue(workloadId, out var last))
            {
                if (_lastBroadcast.TryAdd(workloadId, now)) return true;
                continue;
            }

            if (now - last < _broadcastIntervalTicks) return false;
            if (_lastBroadcast.TryUpdate(workloadId, now, last)) return true;
        }
    }

    private async Task BroadcastAsync(string workloadId)
    {
        await FlushPulsesAsync(workloadId);

        try
        {
            var snapshots = await BuildRoutingSnapshotsAsync(workloadId, CancellationToken.None);
            foreach (var snapshot in snapshots)
                await _broadcaster.BroadcastRoutingStatsUpdatedAsync(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Routing stats broadcast failed for workload {WorkloadId}.", workloadId);
        }
    }
}
