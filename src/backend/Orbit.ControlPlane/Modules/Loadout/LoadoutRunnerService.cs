using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Workloads;
using Orbit.Contracts.Loadout;
using Orbit.Domain.Experiments;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Loadout;

/// <summary>
/// Singleton async load generator. Every DB / orchestrator operation opens its own DI scope.
/// </summary>
public sealed class LoadoutRunnerService : IDisposable
{
    private const string DefaultRequestPath = "/work?cpuMs=15&memMb=2&delayMs=5";

    private sealed record ActiveRun(CancellationTokenSource Cts, Task ExecutionTask);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TrafficRouterSelector _selector;
    private readonly IRealtimeBroadcaster _broadcaster;
    private readonly ILogger<LoadoutRunnerService> _logger;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, ActiveRun> _activeRuns = new();

    public LoadoutRunnerService(
        IServiceScopeFactory scopeFactory,
        TrafficRouterSelector selector,
        IRealtimeBroadcaster broadcaster,
        ILogger<LoadoutRunnerService> logger,
        HttpMessageHandler? handler = null)
    {
        _scopeFactory = scopeFactory;
        _selector = selector;
        _broadcaster = broadcaster;
        _logger = logger;
        handler ??= new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 64,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<(ExperimentRunDto? Run, string? Error, int StatusCode)> StartAsync(
        StartExperimentRequest req, string targetBaseUrl, CancellationToken ct)
    {
        var error = Validate(req, out var canonicalStrategy);
        if (error is not null) return (null, error, 400);

        ExperimentRun run;
        string targetUrl;

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var workloads = sp.GetRequiredService<IWorkloadRepository>();
            var policies = sp.GetRequiredService<IRoutingPolicyRepository>();
            var experiments = sp.GetRequiredService<IExperimentRepository>();

            var workload = await workloads.GetWorkloadAsync(req.WorkloadId, ct);
            if (workload is null) return (null, $"Workload '{req.WorkloadId}' was not found.", 404);

            string routingStrategy;
            if (canonicalStrategy is not null)
            {
                await policies.UpsertPolicyAsync(workload.WorkloadId, canonicalStrategy, ct);
                routingStrategy = canonicalStrategy;
            }
            else
            {
                var policy = await policies.GetPolicyAsync(workload.WorkloadId, ct);
                routingStrategy = string.IsNullOrWhiteSpace(policy?.Strategy)
                    ? TrafficRouterSelector.DefaultStrategyName
                    : policy!.Strategy;
            }

            var path = string.IsNullOrWhiteSpace(req.RequestPath) ? DefaultRequestPath : req.RequestPath.Trim();
            if (!path.StartsWith('/')) path = "/" + path;

            run = new ExperimentRun
            {
                ExperimentId = $"exp-{Guid.NewGuid():N}",
                Name = req.Name.Trim(),
                WorkloadId = workload.WorkloadId,
                WorkloadName = workload.Name,
                SchedulingStrategy = workload.SchedulingStrategy,
                RoutingStrategy = routingStrategy,
                TargetRps = req.TargetRps,
                Concurrency = req.Concurrency,
                DurationSeconds = req.DurationSeconds,
                RampUpSeconds = req.RampUpSeconds,
                RequestPath = path,
                InjectFaultAtSecond = req.InjectFaultAtSecond,
                FaultInjected = false,
                Status = ExperimentStatus.Running,
                Message = "Running load experiment",
                StartedAtUtc = DateTimeOffset.UtcNow
            };
            await experiments.CreateRunAsync(run, ct);

            targetUrl = $"{targetBaseUrl.TrimEnd('/')}/route/{Uri.EscapeDataString(workload.Name)}{path}";
        }

        var runCts = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Task.Run(async () =>
        {
            await gate.Task;
            await ExecuteRunAsync(run, targetUrl, runCts.Token);
        }, CancellationToken.None);

        _activeRuns[run.ExperimentId] = new ActiveRun(runCts, task);
        gate.SetResult();

        return (LoadoutMapper.ToDto(run), null, 202);
    }

    public bool TryCancel(string experimentId)
    {
        if (!_activeRuns.TryGetValue(experimentId, out var active)) return false;
        try
        {
            active.Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        return true;
    }

    public Task WaitForCompletionAsync(string experimentId) =>
        _activeRuns.TryGetValue(experimentId, out var active) ? active.ExecutionTask : Task.CompletedTask;

    private string? Validate(StartExperimentRequest req, out string? canonicalStrategy)
    {
        canonicalStrategy = null;
        if (string.IsNullOrWhiteSpace(req.Name)) return "Name is required.";
        if (string.IsNullOrWhiteSpace(req.WorkloadId)) return "WorkloadId is required.";
        if (req.TargetRps is < 1 or > 200) return "TargetRps must be between 1 and 200.";
        if (req.Concurrency is < 1 or > 32) return "Concurrency must be between 1 and 32.";
        if (req.DurationSeconds is < 2 or > 120) return "DurationSeconds must be between 2 and 120.";
        if (req.RampUpSeconds < 0 || req.RampUpSeconds > req.DurationSeconds)
            return $"RampUpSeconds must be between 0 and {req.DurationSeconds}.";
        if (req.InjectFaultAtSecond is int f && (f < 1 || f > req.DurationSeconds - 1))
            return $"InjectFaultAtSecond must be between 1 and {req.DurationSeconds - 1}.";

        if (!string.IsNullOrWhiteSpace(req.RoutingStrategy))
        {
            canonicalStrategy = _selector.StrategyNames
                .FirstOrDefault(n => string.Equals(n, req.RoutingStrategy.Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonicalStrategy is null)
                return $"Unknown routing strategy '{req.RoutingStrategy}'. Valid: {string.Join(", ", _selector.StrategyNames)}.";
        }

        return null;
    }

    private async Task ExecuteRunAsync(ExperimentRun run, string targetUrl, CancellationToken ct)
    {
        var concurrencyGate = new SemaphoreSlim(run.Concurrency, run.Concurrency);
        var pendingBatch = new ConcurrentQueue<ExperimentSample>();
        var allSamples = new ConcurrentBag<ExperimentSample>();
        var recent = new ConcurrentQueue<(double At, double LatencyMs)>();
        var inflight = new ConcurrentDictionary<long, Task>();
        using var requestCts = new CancellationTokenSource();

        IReadOnlyDictionary<string, (double? Cpu, long? Ram, double? Rtt)> nodeCache =
            new Dictionary<string, (double? Cpu, long? Ram, double? Rtt)>();

        long completed = 0, failed = 0, requestSeq = 0;
        var faultInjected = false;
        var wasCancelled = false;
        string? fatalError = null;
        var sw = Stopwatch.StartNew();

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            double tokens = 0, lastElapsed = 0, lastProgressAt = 0, lastNodeRefreshAt = -10;
            var lastFlush = Stopwatch.StartNew();

            await RefreshNodesAsync();
            lastNodeRefreshAt = 0;

            while (sw.Elapsed.TotalSeconds < run.DurationSeconds)
            {
                if (!await timer.WaitForNextTickAsync(ct)) break;

                var elapsed = sw.Elapsed.TotalSeconds;
                var dt = Math.Max(0, elapsed - lastElapsed);
                lastElapsed = elapsed;

                var effectiveRps = run.RampUpSeconds > 0 && elapsed < run.RampUpSeconds
                    ? Math.Max(1.0, run.TargetRps * (0.1 + 0.9 * (elapsed / run.RampUpSeconds)))
                    : run.TargetRps;

                tokens += effectiveRps * dt;
                // Avoid unbounded bursts after a stall (e.g. slow flush).
                tokens = Math.Min(tokens, Math.Max(2.0, effectiveRps));

                while (tokens >= 1)
                {
                    tokens -= 1;
                    if (!concurrencyGate.Wait(0)) continue; // saturated: drop this slot

                    var id = Interlocked.Increment(ref requestSeq);
                    var cache = nodeCache;
                    inflight[id] = Task.Run(async () =>
                    {
                        try
                        {
                            await SendOneAsync(cache);
                        }
                        finally
                        {
                            concurrencyGate.Release();
                            inflight.TryRemove(id, out _);
                        }
                    }, CancellationToken.None);
                }

                if (elapsed - lastNodeRefreshAt >= 1.0)
                {
                    lastNodeRefreshAt = elapsed;
                    await RefreshNodesAsync();
                }

                if (run.InjectFaultAtSecond is int sec && !faultInjected && elapsed >= sec)
                {
                    faultInjected = true;
                    await InjectFaultAsync(run);
                }

                if (pendingBatch.Count >= 100 || lastFlush.ElapsedMilliseconds >= 500)
                {
                    lastFlush.Restart();
                    await FlushAsync(pendingBatch);
                }

                if (elapsed - lastProgressAt >= 1.0)
                {
                    lastProgressAt = elapsed;
                    await BroadcastProgressAsync(ExperimentStatus.Running, elapsed);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            wasCancelled = true;
        }
        catch (Exception ex)
        {
            fatalError = ex.Message;
            _logger.LogError(ex, "LOADOUT experiment {ExperimentId} failed.", run.ExperimentId);
        }
        finally
        {
            if (ct.IsCancellationRequested) wasCancelled = true;
            try
            {
                var pendingTasks = inflight.Values.ToArray();
                var all = Task.WhenAll(pendingTasks);
                if (wasCancelled)
                {
                    await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(5)));
                    requestCts.Cancel();
                }
                try { await all; } catch { /* request tasks swallow their own errors */ }

                await FlushAsync(pendingBatch);

                var elapsedFinal = sw.Elapsed.TotalSeconds;
                var samples = allSamples.ToList();
                var computed = ExperimentMetricsCalculator.Compute(samples, Math.Max(0.1, elapsedFinal));
                LoadoutMapper.ApplyMetrics(run, computed);
                run.FaultInjected = faultInjected;
                run.CompletedAtUtc = DateTimeOffset.UtcNow;
                run.Status = wasCancelled
                    ? ExperimentStatus.Cancelled
                    : (fatalError is null ? ExperimentStatus.Completed : ExperimentStatus.Failed);
                run.Message = wasCancelled
                    ? $"Cancelled after {elapsedFinal:F1}s ({run.TotalRequests} requests)"
                    : fatalError is null
                        ? $"Completed: {run.TotalRequests} requests, {run.ErrorRatePercent:F1}% errors"
                        : $"Failed: {fatalError}";

                await using (var scope = _scopeFactory.CreateAsyncScope())
                {
                    var repo = scope.ServiceProvider.GetRequiredService<IExperimentRepository>();
                    await repo.UpdateRunAsync(run, CancellationToken.None);
                }

                await BroadcastProgressAsync(run.Status, elapsedFinal, final: true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not finalize LOADOUT experiment {ExperimentId}.", run.ExperimentId);
            }
            finally
            {
                if (_activeRuns.TryRemove(run.ExperimentId, out var active))
                    active.Cts.Dispose();
                concurrencyGate.Dispose();
            }
        }

        // ---- local helpers -------------------------------------------------

        async Task SendOneAsync(IReadOnlyDictionary<string, (double? Cpu, long? Ram, double? Rtt)> cache)
        {
            var startedAt = DateTimeOffset.UtcNow;
            var rs = Stopwatch.StartNew();
            string? nodeId = null, instanceId = null;
            double? upstreamMs = null;
            var retries = 0;
            var status = 0;
            var ok = false;

            try
            {
                using var resp = await _http.GetAsync(targetUrl, requestCts.Token);
                status = (int)resp.StatusCode;
                ok = status is >= 200 and < 300;
                nodeId = FirstHeader(resp, "X-Orbit-Target-Node");
                instanceId = FirstHeader(resp, "X-Orbit-Instance-Id");
                if (double.TryParse(FirstHeader(resp, "X-Orbit-Upstream-Ms"), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var up))
                    upstreamMs = up;
                if (int.TryParse(FirstHeader(resp, "X-Orbit-Retries"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var r))
                    retries = r;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                status = 0;
                ok = false;
            }
            rs.Stop();
            var latencyMs = rs.Elapsed.TotalMilliseconds;

            double? cpu = null, rtt = null;
            long? ram = null;
            if (nodeId is not null && cache.TryGetValue(nodeId, out var n))
                (cpu, ram, rtt) = n;

            var sample = new ExperimentSample
            {
                ExperimentId = run.ExperimentId,
                CapturedAtUtc = startedAt,
                NodeId = nodeId,
                InstanceId = instanceId,
                LatencyMs = latencyMs,
                UpstreamMs = upstreamMs,
                Retries = retries,
                HttpStatusCode = status,
                Succeeded = ok,
                NodeCpuPercent = cpu,
                NodeUsedRamMb = ram,
                NodeRttMs = rtt,
                TargetRps = run.TargetRps,
                Concurrency = run.Concurrency
            };
            pendingBatch.Enqueue(sample);
            allSamples.Add(sample);
            recent.Enqueue((sw.Elapsed.TotalSeconds, latencyMs));
            Interlocked.Increment(ref completed);
            if (!ok) Interlocked.Increment(ref failed);
        }

        async Task RefreshNodesAsync()
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var nodes = await scope.ServiceProvider.GetRequiredService<INodeRepository>()
                    .GetAllNodesAsync(CancellationToken.None);
                var map = new Dictionary<string, (double? Cpu, long? Ram, double? Rtt)>();
                foreach (var n in nodes)
                    map[n.NodeId] = (n.LatestCpuPercent, n.LatestUsedRamMb, n.LastRttMs);
                nodeCache = map;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LOADOUT node cache refresh failed.");
            }
        }

        async Task BroadcastProgressAsync(ExperimentStatus status, double elapsed, bool final = false)
        {
            try
            {
                while (recent.TryPeek(out var head) && head.At < elapsed - 5.0) recent.TryDequeue(out _);
                var window = recent.ToArray();

                double? p95 = null;
                if (window.Length > 0)
                {
                    var sorted = window.Select(w => w.LatencyMs).OrderBy(x => x).ToArray();
                    var idx = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
                    p95 = sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
                }

                var lastSecond = window.Count(w => w.At >= elapsed - 1.0);
                var currentRps = final
                    ? run.AchievedRps
                    : lastSecond / Math.Min(1.0, Math.Max(0.25, elapsed));

                await _broadcaster.BroadcastExperimentProgressAsync(new ExperimentProgressDto(
                    run.ExperimentId,
                    status.ToString(),
                    Math.Round(elapsed, 2),
                    run.DurationSeconds,
                    Interlocked.Read(ref completed),
                    Interlocked.Read(ref failed),
                    Math.Round(currentRps, 2),
                    final && run.P95LatencyMs is not null ? run.P95LatencyMs : p95,
                    faultInjected), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LOADOUT progress broadcast failed.");
            }
        }
    }

    private async Task FlushAsync(ConcurrentQueue<ExperimentSample> pending)
    {
        if (pending.IsEmpty) return;
        var batch = new List<ExperimentSample>();
        while (pending.TryDequeue(out var s)) batch.Add(s);
        if (batch.Count == 0) return;

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var repo = scope.ServiceProvider.GetRequiredService<IExperimentRepository>();
            await repo.AddSamplesBatchAsync(batch, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist {Count} LOADOUT samples.", batch.Count);
        }
    }

    private async Task InjectFaultAsync(ExperimentRun run)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var workloads = scope.ServiceProvider.GetRequiredService<IWorkloadRepository>();
            var instances = await workloads.GetDeploymentsAsync(run.WorkloadId, CancellationToken.None);
            var target = instances.FirstOrDefault(i => i.Status == DeploymentStatus.Running);
            if (target is null)
            {
                _logger.LogWarning("LOADOUT fault injection skipped for {ExperimentId}: no running instance.", run.ExperimentId);
                return;
            }

            var orchestrator = scope.ServiceProvider.GetService<DeploymentOrchestrator>();
            if (orchestrator is null) return;

            await orchestrator.StopAsync(
                target.InstanceId, $"LOADOUT fault injection ({run.ExperimentId})", CancellationToken.None);
            _logger.LogInformation("LOADOUT injected fault: stopped {InstanceId} for {ExperimentId}.",
                target.InstanceId, run.ExperimentId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LOADOUT fault injection failed for {ExperimentId}.", run.ExperimentId);
        }
    }

    private static string? FirstHeader(HttpResponseMessage resp, string name) =>
        resp.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    public void Dispose()
    {
        foreach (var active in _activeRuns.Values)
        {
            try { active.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        _http.Dispose();
    }
}
