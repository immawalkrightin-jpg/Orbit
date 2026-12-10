using System.Collections.Concurrent;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.Domain.Nodes;
using Xunit;

namespace Orbit.UnitTests.Nodes;

public sealed class WorkerTcpGatewayTests : IAsyncLifetime
{
    private const string NodeId = "node-test";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly FakeNodeRepository _repo = new();
    private readonly FakeBroadcaster _broadcaster = new();
    private readonly ServiceProvider _services;
    private readonly WorkerTcpGatewayService _gateway;

    public WorkerTcpGatewayTests()
    {
        _services = new ServiceCollection()
            .AddScoped<INodeRepository>(_ => _repo)
            .BuildServiceProvider();

        _gateway = new WorkerTcpGatewayService(
            _services.GetRequiredService<IServiceScopeFactory>(),
            _broadcaster,
            Options.Create(new TcpGatewayOptions
            {
                Port = 0,
                PingInterval = TimeSpan.FromMilliseconds(80),
                HandshakeTimeout = TimeSpan.FromSeconds(2)
            }),
            NullLogger<WorkerTcpGatewayService>.Instance);
    }

    public async Task InitializeAsync()
    {
        await _gateway.StartAsync(CancellationToken.None);
        await _gateway.Ready.WaitAsync(Timeout);
    }

    public async Task DisposeAsync()
    {
        await _gateway.StopAsync(CancellationToken.None);
        _gateway.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task RegisterPingTelemetry_UpdatesRepositoryAndBroadcasts()
    {
        using var client = await ConnectAsync();
        await RegisterAsync(client);

        var ping = (await ReadUntilAsync(client, MessageType.Ping)).GetPayload<PingPayload>();
        await SendAsync(client, MessageType.Pong, new PongPayload(NodeId, ping.Nonce, ping.SentUnixMs));
        await SendAsync(client, MessageType.Telemetry, new TelemetryPayload(NodeId, 25, 1024, 3072));

        await WaitUntilAsync(() => !_broadcaster.Samples.IsEmpty);

        var node = Assert.Single(await _repo.GetAllNodesAsync(CancellationToken.None));
        Assert.Equal(NodeStatus.Online, node.Status);
        Assert.NotNull(node.LastRttMs);
        Assert.True(node.LastRttMs >= 0);
        Assert.Single(await _repo.GetTelemetryAsync(NodeId, 10, CancellationToken.None));
        Assert.NotEmpty(_broadcaster.Nodes);
        Assert.NotEmpty(_broadcaster.Events);
    }

    [Fact]
    public async Task HeartbeatBeforeRegister_ReturnsErrorAndCloses()
    {
        using var client = await ConnectAsync();
        await SendAsync(client, MessageType.Heartbeat, new HeartbeatPayload(NodeId, 1));

        var reply = await ReadAsync(client);

        Assert.NotNull(reply);
        Assert.Equal(MessageType.Error, reply.Type);
        Assert.Equal("INVALID_HANDSHAKE", reply.GetPayload<ErrorPayload>().Code);
        Assert.Null(await ReadAsync(client));
        Assert.Empty(await _repo.GetAllNodesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AbruptDisconnect_LogsEventAndAcceptsReconnect()
    {
        using (var first = await ConnectAsync())
        {
            await RegisterAsync(first);
        }

        await WaitUntilAsync(() => HasEvent(NodeEventType.Disconnected));

        using var second = await ConnectAsync();
        await RegisterAsync(second);

        Assert.True(HasEvent(NodeEventType.Reconnected));
    }

    private bool HasEvent(NodeEventType type) =>
        _broadcaster.Events.Any(e => e.EventType == type.ToString());

    private async Task<TcpClient> ConnectAsync()
    {
        var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", _gateway.BoundPort).WaitAsync(Timeout);
        return client;
    }

    private static async Task RegisterAsync(TcpClient client)
    {
        await SendAsync(client, MessageType.Register, new RegisterPayload(
            NodeId, "Test Node", "test-host", "local", 4, 4096, [new CapabilityDto("gpu", "none", true)]));

        var ack = await ReadUntilAsync(client, MessageType.RegisterAck);
        Assert.True(ack.GetPayload<RegisterAckPayload>().Accepted);
    }

    private static async Task SendAsync<T>(TcpClient client, MessageType type, T payload)
    {
        using var cts = new CancellationTokenSource(Timeout);
        await TcpFrameCodec.WriteAsync(client.GetStream(), ProtocolEnvelope.Create(type, payload), cts.Token);
    }

    private static async Task<ProtocolEnvelope?> ReadAsync(TcpClient client)
    {
        using var cts = new CancellationTokenSource(Timeout);
        return await TcpFrameCodec.ReadAsync(client.GetStream(), cts.Token);
    }

    private static async Task<ProtocolEnvelope> ReadUntilAsync(TcpClient client, MessageType type)
    {
        while (true)
        {
            var frame = await ReadAsync(client);
            Assert.NotNull(frame);
            if (frame.Type == type) return frame;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(Timeout);
        while (!condition())
            await Task.Delay(10, cts.Token);
    }

    private sealed class FakeBroadcaster : IRealtimeBroadcaster
    {
        public ConcurrentQueue<NodeSummaryDto> Nodes { get; } = new();
        public ConcurrentQueue<TelemetrySampleDto> Samples { get; } = new();
        public ConcurrentQueue<NodeEventDto> Events { get; } = new();

        public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default)
        {
            Nodes.Enqueue(node);
            return Task.CompletedTask;
        }

        public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default)
        {
            Samples.Enqueue(sample);
            return Task.CompletedTask;
        }

        public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default)
        {
            Events.Enqueue(nodeEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNodeRepository : INodeRepository
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, WorkerNode> _nodes = new();
        private readonly List<NodeTelemetrySnapshot> _telemetry = new();
        private readonly List<NodeEvent> _events = new();

        public Task UpsertNodeAsync(WorkerNode node, IReadOnlyCollection<NodeCapability> capabilities, CancellationToken ct)
        {
            lock (_gate) _nodes[node.NodeId] = node;
            return Task.CompletedTask;
        }

        public Task RecordTelemetryAsync(NodeTelemetrySnapshot snapshot, int maxRetainedPerNode = 500, CancellationToken ct = default)
        {
            lock (_gate) _telemetry.Add(snapshot);
            return Task.CompletedTask;
        }

        public Task UpdateNodeHealthAsync(string nodeId, NodeStatus status, DateTimeOffset lastSeenUtc, double? lastRttMs, CancellationToken ct)
        {
            lock (_gate)
            {
                var node = _nodes[nodeId];
                node.Status = status;
                node.LastSeenUtc = lastSeenUtc;
                node.LastRttMs = lastRttMs ?? node.LastRttMs;
            }
            return Task.CompletedTask;
        }

        public Task AddEventAsync(NodeEvent nodeEvent, CancellationToken ct)
        {
            lock (_gate) _events.Add(nodeEvent);
            return Task.CompletedTask;
        }

        public Task<List<WorkerNode>> GetAllNodesAsync(CancellationToken ct)
        {
            lock (_gate) return Task.FromResult(_nodes.Values.ToList());
        }

        public Task<(WorkerNode Node, NodeTelemetrySnapshot? Latest)?> GetNodeWithLatestTelemetryAsync(string nodeId, CancellationToken ct)
        {
            lock (_gate)
            {
                (WorkerNode Node, NodeTelemetrySnapshot? Latest)? result = null;
                if (_nodes.TryGetValue(nodeId, out var node))
                {
                    // A snapshot of the status, as a database read would return.
                    var copy = new WorkerNode
                    {
                        NodeId = node.NodeId,
                        DisplayName = node.DisplayName,
                        Hostname = node.Hostname,
                        Region = node.Region,
                        Status = node.Status,
                        LastSeenUtc = node.LastSeenUtc,
                        LastRttMs = node.LastRttMs
                    };
                    result = (copy, _telemetry.LastOrDefault(t => t.NodeId == nodeId));
                }
                return Task.FromResult(result);
            }
        }

        public Task<bool> NodeExistsAsync(string nodeId, CancellationToken ct)
        {
            lock (_gate) return Task.FromResult(_nodes.ContainsKey(nodeId));
        }

        public Task<List<NodeTelemetrySnapshot>> GetTelemetryAsync(string nodeId, int limit, CancellationToken ct)
        {
            lock (_gate) return Task.FromResult(_telemetry.Where(t => t.NodeId == nodeId).TakeLast(limit).ToList());
        }

        public Task<List<NodeEvent>> GetRecentEventsAsync(int limit, CancellationToken ct)
        {
            lock (_gate) return Task.FromResult(_events.TakeLast(limit).Reverse().ToList());
        }
    }
}
