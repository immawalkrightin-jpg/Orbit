using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.Domain.Nodes;

namespace Orbit.ControlPlane.Modules.Nodes;

public class HeartbeatReaperService(
    IServiceScopeFactory scopeFactory,
    IRealtimeBroadcaster broadcaster,
    NodeHealthEvaluator evaluator,
    IOptions<TcpGatewayOptions> options,
    ILogger<HeartbeatReaperService> logger) : BackgroundService
{
    private readonly TcpGatewayOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.ReaperInterval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReapAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Heartbeat reaper tick failed.");
                }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task ReapAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();

        foreach (var node in await repo.GetAllNodesAsync(ct))
        {
            var next = evaluator.Evaluate(node.Status, node.LastSeenUtc, DateTimeOffset.UtcNow,
                _options.DegradedAfter, _options.OfflineAfter);
            if (next == node.Status || next == NodeStatus.Online) continue;

            // LastSeenUtc is passed through unchanged: the node has not been heard from.
            await repo.UpdateNodeHealthAsync(node.NodeId, next, node.LastSeenUtc, null, ct);

            var offline = next == NodeStatus.Offline;
            await WorkerTcpGatewayService.LogEventAsync(repo, broadcaster, node.NodeId,
                offline ? NodeEventType.Offline : NodeEventType.Degraded,
                offline ? "Worker is offline: heartbeat timed out." : "Worker is degraded: heartbeat is late.", ct);

            node.Status = next;
            await broadcaster.BroadcastNodeUpdatedAsync(NodeMapper.ToSummary(node), ct);
        }
    }
}
