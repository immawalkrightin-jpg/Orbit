using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Workloads;

/// <summary>Fails deployments whose resource lease expired because the worker stopped renewing it.</summary>
public class LeaseReaperService(
    IServiceScopeFactory scopeFactory,
    IRealtimeBroadcaster broadcaster,
    IOptions<TcpGatewayOptions> options,
    ILogger<LeaseReaperService> logger) : BackgroundService
{
    private readonly TcpGatewayOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.LeaseReaperInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReapOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Lease reaper tick failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    internal async Task ReapOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkloadRepository>();

        var expired = await repo.ExpireStaleLeasesAsync(DateTimeOffset.UtcNow, ct);
        foreach (var instanceId in expired)
        {
            var instance = await repo.GetDeploymentAsync(instanceId, ct);
            if (instance is null) continue;
            if (instance.Status is not (DeploymentStatus.Pending or DeploymentStatus.Starting or DeploymentStatus.Running))
                continue;

            var updated = await repo.UpdateInstanceStatusAsync(
                instanceId, DeploymentStatus.Failed, "Resource lease expired", null, null, null, ct);
            if (updated is null) continue;

            logger.LogWarning("Lease for instance {InstanceId} on node {NodeId} expired; marked Failed.",
                instanceId, updated.NodeId);

            var name = (await repo.GetWorkloadAsync(updated.WorkloadId, ct))?.Name ?? updated.WorkloadId;
            await broadcaster.BroadcastDeploymentUpdatedAsync(WorkloadMapper.ToDto(updated, name), ct);
        }
    }
}
