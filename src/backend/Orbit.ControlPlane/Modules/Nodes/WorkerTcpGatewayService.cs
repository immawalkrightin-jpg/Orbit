using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Workloads;
using Orbit.Contracts.Protocol;
using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Nodes;

public class WorkerTcpGatewayService(
    IServiceScopeFactory scopeFactory,
    IRealtimeBroadcaster broadcaster,
    IOptions<TcpGatewayOptions> options,
    ILogger<WorkerTcpGatewayService> logger) : BackgroundService, IWorkerCommandDispatcher
{
    private const int MaxPendingPings = 32;

    private readonly TcpGatewayOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, WorkerConnection> _connections = new();
    private readonly SemaphoreSlim _registrationLock = new(1, 1);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int BoundPort { get; private set; }
    public Task Ready => _ready.Task;

    public bool IsNodeConnected(string nodeId) =>
        _connections.TryGetValue(nodeId, out var connection) && connection.Registered;

    public async Task<bool> TrySendAsync<T>(string nodeId, MessageType type, T payload, CancellationToken ct = default)
    {
        if (!_connections.TryGetValue(nodeId, out var connection) || !connection.Registered) return false;

        try
        {
            ct.ThrowIfCancellationRequested();
            await connection.SendAsync(type, payload);
            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            logger.LogInformation(ex, "Could not send {Type} to worker {NodeId}.", type, nodeId);
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listener = new TcpListener(IPAddress.Any, _options.Port);
        var handlers = new ConcurrentDictionary<Task, byte>();
        try
        {
            listener.Start();
            BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ready.TrySetResult();
            logger.LogInformation("Worker TCP gateway listening on port {Port}.", BoundPort);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(stoppingToken);
                    var handler = HandleConnectionAsync(client, stoppingToken);
                    handlers.TryAdd(handler, 0);
                    _ = handler.ContinueWith(t => handlers.TryRemove(t, out _), TaskScheduler.Default);
                }
                catch (SocketException ex)
                {
                    logger.LogWarning(ex, "Failed to accept a worker connection.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            throw;
        }
        finally
        {
            _ready.TrySetCanceled();
            listener.Stop();
            await Task.WhenAll(handlers.Keys);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken stoppingToken)
    {
        using var ownedClient = client;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        WorkerConnection? connection = null;
        var pingTask = Task.CompletedTask;

        try
        {
            client.NoDelay = true;
            connection = new WorkerConnection(client, cts);

            if (!await RegisterAsync(connection, stoppingToken)) return;

            pingTask = PingLoopAsync(connection);
            await ReceiveLoopAsync(connection);
        }
        catch (OperationCanceledException)
        {
            // Handshake timeout, replaced connection, or shutdown.
        }
        catch (ProtocolFramingException ex)
        {
            logger.LogWarning(ex, "Invalid frame from worker {NodeId}; closing connection.", connection?.NodeId);
            if (connection is not null) await TrySendErrorAsync(connection, "INVALID_FRAME", "Invalid protocol frame.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            logger.LogInformation(ex, "Connection to worker {NodeId} was lost.", connection?.NodeId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Connection handler failed for worker {NodeId}.", connection?.NodeId);
        }
        finally
        {
            connection?.Close();
            await pingTask;
            if (connection is not null) await CleanUpAsync(connection, stoppingToken);
        }
    }

    private async Task<bool> RegisterAsync(WorkerConnection connection, CancellationToken stoppingToken)
    {
        ProtocolEnvelope? first;
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(connection.Token))
        {
            handshake.CancelAfter(_options.HandshakeTimeout);
            first = await TcpFrameCodec.ReadAsync(connection.Stream, handshake.Token);
        }
        if (first is null) return false;

        RegisterPayload? reg = null;
        if (first.Type == MessageType.Register)
        {
            try { reg = first.GetPayload<RegisterPayload>(); }
            catch (Exception ex) { logger.LogWarning(ex, "Malformed Register payload."); }
        }

        if (reg is null || string.IsNullOrWhiteSpace(reg.NodeId))
        {
            await TrySendErrorAsync(connection, "INVALID_HANDSHAKE", "The first frame must be a Register with a NodeId.");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_options.SharedToken))
        {
            var expected = Encoding.UTF8.GetBytes(_options.SharedToken.Trim());
            var presented = Encoding.UTF8.GetBytes(reg.AuthToken ?? string.Empty);
            var valid = presented.Length == expected.Length && CryptographicOperations.FixedTimeEquals(presented, expected);
            if (!valid)
            {
                logger.LogWarning("Rejected worker {NodeId}: invalid or missing gateway auth token.", reg.NodeId);
                await connection.SendAsync(MessageType.RegisterAck,
                    new RegisterAckPayload(false, "Invalid or missing gateway auth token.", _options.HeartbeatIntervalSeconds),
                    first.CorrelationId);
                return false;
            }
        }

        var ct = connection.Token;
        await _registrationLock.WaitAsync(ct);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            var existed = await repo.NodeExistsAsync(reg.NodeId, ct);

            connection.NodeId = reg.NodeId;
            var stale = _connections.GetValueOrDefault(reg.NodeId);
            // Store before closing, so the stale handler's cleanup sees it was replaced.
            _connections[reg.NodeId] = connection;
            stale?.Close();

            var now = DateTimeOffset.UtcNow;
            var node = new WorkerNode
            {
                NodeId = reg.NodeId,
                DisplayName = reg.DisplayName,
                Hostname = reg.Hostname,
                Region = reg.Region,
                TotalCpuCores = reg.TotalCpuCores,
                TotalRamMb = reg.TotalRamMb,
                Status = NodeStatus.Online,
                LastSeenUtc = now,
                RegisteredAtUtc = now
            };
            var capabilities = (reg.Capabilities ?? [])
                .Select(c => new NodeCapability { NodeId = reg.NodeId, Key = c.Key, Value = c.Value, IsSimulated = c.IsSimulated })
                .ToList();

            await repo.UpsertNodeAsync(node, capabilities, ct);
            connection.Registered = true;

            await LogEventAsync(repo, broadcaster, reg.NodeId,
                existed ? NodeEventType.Reconnected : NodeEventType.Registered,
                existed ? "Worker reconnected." : "Worker registered.", ct);
            await BroadcastNodeAsync(repo, reg.NodeId, ct);
        }
        finally
        {
            _registrationLock.Release();
        }

        await connection.SendAsync(MessageType.RegisterAck,
            new RegisterAckPayload(true, "Registered", _options.HeartbeatIntervalSeconds), first.CorrelationId);
        return true;
    }

    private async Task PingLoopAsync(WorkerConnection connection)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.PingInterval);
            while (await timer.WaitForNextTickAsync(connection.Token))
            {
                if (connection.PendingPings.Count >= MaxPendingPings) connection.PendingPings.Clear();

                var nonce = Guid.NewGuid().ToString("N");
                connection.PendingPings[nonce] = Stopwatch.GetTimestamp();
                await connection.SendAsync(MessageType.Ping,
                    new PingPayload(nonce, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            }
        }
        catch (OperationCanceledException)
        {
            // Connection closing.
        }
        catch (Exception ex)
        {
            logger.LogInformation(ex, "Ping to worker {NodeId} failed; closing connection.", connection.NodeId);
            connection.Close();
        }
    }

    private async Task ReceiveLoopAsync(WorkerConnection connection)
    {
        while (await TcpFrameCodec.ReadAsync(connection.Stream, connection.Token) is { } frame)
        {
            try
            {
                await HandleFrameAsync(connection, frame);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or IOException or SocketException or ObjectDisposedException))
            {
                logger.LogWarning(ex, "Could not process {Type} from worker {NodeId}.", frame.Type, connection.NodeId);
                await connection.SendAsync(MessageType.Error,
                    new ErrorPayload("PROCESSING_FAILED", "The frame could not be processed."), frame.CorrelationId);
            }
        }
    }

    private async Task HandleFrameAsync(WorkerConnection connection, ProtocolEnvelope frame)
    {
        var ct = connection.Token;
        var nodeId = connection.NodeId!;

        switch (frame.Type)
        {
            case MessageType.Pong:
            {
                var pong = frame.GetPayload<PongPayload>();
                if (!connection.PendingPings.TryRemove(pong.Nonce, out var sentAt)) return;
                var rttMs = Math.Round(Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds, 2);
                connection.LastRttMs = rttMs;

                await using var scope = scopeFactory.CreateAsyncScope();
                var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();
                await MarkOnlineAsync(repo, nodeId, rttMs, ct);
                await BroadcastNodeAsync(repo, nodeId, ct);
                break;
            }
            case MessageType.Heartbeat:
            {
                frame.GetPayload<HeartbeatPayload>(); // Rejects malformed payloads.

                await using var scope = scopeFactory.CreateAsyncScope();
                var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();
                await MarkOnlineAsync(repo, nodeId, null, ct);
                await RenewLeasesAsync(scope, nodeId, ct);
                await BroadcastNodeAsync(repo, nodeId, ct);
                break;
            }
            case MessageType.Telemetry:
            {
                var telemetry = frame.GetPayload<TelemetryPayload>();
                var snapshot = new NodeTelemetrySnapshot
                {
                    NodeId = nodeId,
                    CapturedAtUtc = DateTimeOffset.UtcNow,
                    CpuUsagePercent = telemetry.CpuUsagePercent,
                    UsedRamMb = telemetry.UsedRamMb,
                    AvailableRamMb = telemetry.AvailableRamMb,
                    RttMs = connection.LastRttMs
                };

                await using var scope = scopeFactory.CreateAsyncScope();
                var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();
                await repo.RecordTelemetryAsync(snapshot, ct: ct);
                await MarkOnlineAsync(repo, nodeId, null, ct);
                await RenewLeasesAsync(scope, nodeId, ct);
                await broadcaster.BroadcastTelemetryUpdatedAsync(NodeMapper.ToSample(snapshot), ct);
                await BroadcastNodeAsync(repo, nodeId, ct);
                break;
            }
            case MessageType.DeployWorkloadAck:
            {
                var ack = frame.GetPayload<DeployWorkloadAckPayload>();
                var status = !ack.Accepted
                    ? DeploymentStatus.Failed
                    : ack.Port.HasValue ? DeploymentStatus.Running : DeploymentStatus.Starting;
                await ApplyInstanceUpdateAsync(connection, frame, ack.InstanceId, status,
                    ack.Message, ack.Host, ack.Port, ack.ProcessId);
                break;
            }
            case MessageType.WorkloadStatus:
            {
                var update = frame.GetPayload<WorkloadStatusPayload>();
                if (!Enum.TryParse<DeploymentStatus>(update.Status, ignoreCase: true, out var status)
                    || !Enum.IsDefined(status))
                {
                    await connection.SendAsync(MessageType.Error,
                        new ErrorPayload("INVALID_STATUS", $"Unknown workload status '{update.Status}'."),
                        frame.CorrelationId);
                    break;
                }
                await ApplyInstanceUpdateAsync(connection, frame, update.InstanceId, status,
                    update.Message, update.Host, update.Port, update.ProcessId);
                break;
            }
            default:
                logger.LogWarning("Unexpected {Type} frame from worker {NodeId}.", frame.Type, nodeId);
                await connection.SendAsync(MessageType.Error,
                    new ErrorPayload("UNEXPECTED_MESSAGE", $"Unexpected message type {frame.Type}."), frame.CorrelationId);
                break;
        }
    }

    // Optional dependency: Stage 1 tests don't register IWorkloadRepository.
    private async Task RenewLeasesAsync(AsyncServiceScope scope, string nodeId, CancellationToken ct)
    {
        var workloadRepo = scope.ServiceProvider.GetService<IWorkloadRepository>();
        if (workloadRepo is null) return;
        await workloadRepo.RenewNodeLeasesAsync(nodeId, _options.LeaseTtl, ct);
    }

    private async Task ApplyInstanceUpdateAsync(
        WorkerConnection connection, ProtocolEnvelope frame, string instanceId, DeploymentStatus status,
        string message, string? host, int? port, int? processId)
    {
        var ct = connection.Token;
        await using var scope = scopeFactory.CreateAsyncScope();
        var workloadRepo = scope.ServiceProvider.GetService<IWorkloadRepository>();
        if (workloadRepo is null) return;

        var current = await workloadRepo.GetDeploymentAsync(instanceId, ct);
        if (current is null || current.NodeId != connection.NodeId)
        {
            // Also rejects a worker reporting on another node's instance.
            await connection.SendAsync(MessageType.Error,
                new ErrorPayload("UNKNOWN_INSTANCE", $"Instance '{instanceId}' is not assigned to this node."),
                frame.CorrelationId);
            return;
        }

        if (current.Status is DeploymentStatus.Stopped or DeploymentStatus.Failed)
        {
            logger.LogDebug("Ignoring {Status} for terminal instance {InstanceId}.", status, instanceId);
            return;
        }

        var updated = await workloadRepo.UpdateInstanceStatusAsync(instanceId, status, message, host, port, processId, ct);
        if (updated is null) return;

        var name = (await workloadRepo.GetWorkloadAsync(updated.WorkloadId, ct))?.Name ?? updated.WorkloadId;
        await broadcaster.BroadcastDeploymentUpdatedAsync(WorkloadMapper.ToDto(updated, name), ct);
    }

    private async Task MarkOnlineAsync(INodeRepository repo, string nodeId, double? rttMs, CancellationToken ct)
    {
        var previous = (await repo.GetNodeWithLatestTelemetryAsync(nodeId, ct))?.Node.Status;
        await repo.UpdateNodeHealthAsync(nodeId, NodeStatus.Online, DateTimeOffset.UtcNow, rttMs, ct);
        if (previous is not null && previous != NodeStatus.Online)
            await LogEventAsync(repo, broadcaster, nodeId, NodeEventType.Reconnected, "Worker is online again.", ct);
    }

    private async Task BroadcastNodeAsync(INodeRepository repo, string nodeId, CancellationToken ct)
    {
        var found = await repo.GetNodeWithLatestTelemetryAsync(nodeId, ct);
        if (found is { } result)
            await broadcaster.BroadcastNodeUpdatedAsync(NodeMapper.ToSummary(result.Node), ct);
    }

    internal static async Task LogEventAsync(
        INodeRepository repo, IRealtimeBroadcaster broadcaster,
        string nodeId, NodeEventType type, string message, CancellationToken ct)
    {
        var nodeEvent = new NodeEvent
        {
            NodeId = nodeId,
            EventType = type,
            Message = message,
            OccurredAtUtc = DateTimeOffset.UtcNow
        };
        await repo.AddEventAsync(nodeEvent, ct);
        await broadcaster.BroadcastNodeEventLoggedAsync(NodeMapper.ToEventDto(nodeEvent), ct);
    }

    private async Task CleanUpAsync(WorkerConnection connection, CancellationToken stoppingToken)
    {
        if (connection.NodeId is not { } nodeId) return;

        // Removes the entry only if it is still this instance, not a newer reconnect.
        var wasCurrent = _connections.TryRemove(new KeyValuePair<string, WorkerConnection>(nodeId, connection));
        if (!wasCurrent || !connection.Registered || stoppingToken.IsCancellationRequested) return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var repo = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await LogEventAsync(repo, broadcaster, nodeId, NodeEventType.Disconnected, "Worker disconnected.", stoppingToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not log the disconnect of worker {NodeId}.", nodeId);
        }
    }

    private async Task TrySendErrorAsync(WorkerConnection connection, string code, string message)
    {
        try
        {
            await connection.SendAsync(MessageType.Error, new ErrorPayload(code, message));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not send {Code} to a worker.", code);
        }
    }

    private sealed class WorkerConnection(TcpClient client, CancellationTokenSource cts)
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public NetworkStream Stream { get; } = client.GetStream();
        public CancellationToken Token { get; } = cts.Token;
        public ConcurrentDictionary<string, long> PendingPings { get; } = new();
        public string? NodeId { get; set; }
        public bool Registered { get; set; }
        public double? LastRttMs { get; set; }

        public async Task SendAsync<T>(MessageType type, T payload, string? correlationId = null)
        {
            await _writeLock.WaitAsync(Token);
            try
            {
                await TcpFrameCodec.WriteAsync(Stream, ProtocolEnvelope.Create(type, payload, correlationId), Token);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        // Safe to call more than once, and from another connection's handler.
        public void Close()
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            client.Dispose();
        }
    }
}
