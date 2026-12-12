using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orbit.Contracts.Protocol;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Domain.Nodes;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Nodes;

public class GatewayAuthTokenTests
{
    private const string SharedToken = "orbit-lab-secret";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Gateway_RejectsWorker_WithMissingOrWrongAuthToken()
    {
        await using var harness = await GatewayHarness.StartAsync();

        var missing = await harness.RegisterAsync("auth-node-missing", null);
        Assert.False(missing.Accepted);
        Assert.Contains("auth token", missing.Message, StringComparison.OrdinalIgnoreCase);

        var wrong = await harness.RegisterAsync("auth-node-wrong", "wrong");
        Assert.False(wrong.Accepted);
        Assert.Contains("auth token", wrong.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0, harness.RegisteredNodeCount);
    }

    [Fact]
    public async Task Gateway_AcceptsWorker_WithValidAuthToken()
    {
        await using var harness = await GatewayHarness.StartAsync();

        var ack = await harness.RegisterAsync("auth-node-valid", SharedToken);

        Assert.True(ack.Accepted);
        Assert.Equal(1, harness.RegisteredNodeCount);
    }

    private sealed class GatewayHarness : IAsyncDisposable
    {
        private readonly WorkerTcpGatewayService _gateway;
        private readonly ServiceProvider _services;
        private readonly RecordingProxy _repository;

        private GatewayHarness(WorkerTcpGatewayService gateway, ServiceProvider services, RecordingProxy repository)
        {
            _gateway = gateway;
            _services = services;
            _repository = repository;
        }

        public int RegisteredNodeCount => _repository.CountCalls("UpsertNodeAsync");

        public static async Task<GatewayHarness> StartAsync()
        {
            var repoInterface = DispatchProxy.Create<INodeRepository, RecordingProxy>();
            var broadcaster = DispatchProxy.Create<IRealtimeBroadcaster, RecordingProxy>();

            var services = new ServiceCollection()
                .AddSingleton(repoInterface)
                .BuildServiceProvider();

            var options = Options.Create(new TcpGatewayOptions
            {
                Port = 0,
                SharedToken = SharedToken,
                HandshakeTimeout = TimeSpan.FromSeconds(5),
                PingInterval = TimeSpan.FromMinutes(5),
            });

            var gateway = new WorkerTcpGatewayService(
                services.GetRequiredService<IServiceScopeFactory>(),
                broadcaster,
                options,
                NullLogger<WorkerTcpGatewayService>.Instance);

            await gateway.StartAsync(CancellationToken.None);
            await gateway.Ready.WaitAsync(TestTimeout);

            return new GatewayHarness(gateway, services, (RecordingProxy)(object)repoInterface);
        }

        public async Task<RegisterAckPayload> RegisterAsync(string nodeId, string? authToken)
        {
            using var cts = new CancellationTokenSource(TestTimeout);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, _gateway.BoundPort, cts.Token);
            var stream = client.GetStream();

            var payload = new RegisterPayload(
                nodeId, "Auth Test Node", "test-host", "lab", 4, 8192, new List<CapabilityDto>(), authToken);
            await TcpFrameCodec.WriteAsync(stream, ProtocolEnvelope.Create(MessageType.Register, payload), cts.Token);

            var reply = await TcpFrameCodec.ReadAsync(stream, cts.Token);
            Assert.NotNull(reply);
            Assert.Equal(MessageType.RegisterAck, reply!.Type);
            return reply.GetPayload<RegisterAckPayload>();
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TestTimeout);
                await _gateway.StopAsync(cts.Token);
            }
            finally
            {
                _gateway.Dispose();
                await _services.DisposeAsync();
            }
        }
    }

    public class RecordingProxy : DispatchProxy
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public int CountCalls(string methodName) => _calls.Count(call => call == methodName);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            _calls.Enqueue(targetMethod.Name);

            var returnType = targetMethod.ReturnType;
            if (returnType == typeof(void)) return null;
            if (returnType == typeof(Task)) return Task.CompletedTask;
            if (returnType == typeof(ValueTask)) return default(ValueTask);

            if (returnType.IsGenericType)
            {
                var definition = returnType.GetGenericTypeDefinition();
                var resultType = returnType.GetGenericArguments()[0];
                var result = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                if (definition == typeof(Task<>))
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [result]);
                if (definition == typeof(ValueTask<>))
                    return Activator.CreateInstance(returnType, result);
            }

            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }
}
