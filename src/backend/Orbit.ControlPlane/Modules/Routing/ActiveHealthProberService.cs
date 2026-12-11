using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Routing;

public sealed class ActiveHealthProberService(
    IServiceScopeFactory scopeFactory,
    InstanceMetricsTracker metrics,
    InstanceCircuitBreaker circuitBreaker,
    ILogger<ActiveHealthProberService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(1.5) };
    private HashSet<string> _known = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ProbeAllAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Health probe cycle failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }

    private async Task ProbeAllAsync(CancellationToken ct)
    {
        var targets = new List<(string InstanceId, string Url)>();
        var runningIds = new HashSet<string>(StringComparer.Ordinal);

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IWorkloadRepository>();
            var workloads = await repo.GetAllWorkloadsAsync(ct);
            var healthPaths = workloads.ToDictionary(w => w.WorkloadId, w => NormalizePath(w.HealthPath), StringComparer.Ordinal);
            var deployments = await repo.GetDeploymentsAsync(null, ct);

            foreach (var instance in deployments)
            {
                if (instance.Status != DeploymentStatus.Running) continue;

                runningIds.Add(instance.InstanceId);

                if (string.IsNullOrWhiteSpace(instance.Host)) continue;
                if (instance.Port is not int port || port <= 0) continue;

                var path = healthPaths.TryGetValue(instance.WorkloadId, out var found) ? found : "/health";
                targets.Add((instance.InstanceId, $"http://{instance.Host}:{port}{path}"));
            }
        }

        foreach (var staleId in _known.Where(id => !runningIds.Contains(id)).ToList())
        {
            metrics.Remove(staleId);
            circuitBreaker.Remove(staleId);
        }

        _known = runningIds;

        await Task.WhenAll(targets.Select(t => ProbeAsync(t.InstanceId, t.Url, ct)));
    }

    private async Task ProbeAsync(string instanceId, string url, CancellationToken ct)
    {
        var healthy = false;

        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            healthy = response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Health probe to {Url} failed.", url);
        }

        metrics.RecordHealthProbe(instanceId, healthy, DateTimeOffset.UtcNow);

        if (!healthy)
            circuitBreaker.RecordFailure(instanceId);
        else if (circuitBreaker.GetState(instanceId) == CircuitState.HalfOpen)
            logger.LogDebug("Instance {InstanceId} probe passed while HalfOpen; recovery is left to live traffic.", instanceId);
    }

    private static string NormalizePath(string? healthPath)
    {
        var path = string.IsNullOrWhiteSpace(healthPath) ? "/health" : healthPath.Trim();
        return path.StartsWith('/') ? path : "/" + path;
    }
}
