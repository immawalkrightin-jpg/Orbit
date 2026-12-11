using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Routing;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Routing;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Routing;

public class ReverseProxyFailoverTests
{
    private sealed class MockUpstream : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly string _name;
        private int _handled;

        public volatile bool Dead;

        public MockUpstream(string name)
        {
            _name = name;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public int Handled => Volatile.Read(ref _handled);

        public string Body => $"hello from {_name}";

        private async Task AcceptLoopAsync()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                if (Dead) return;

                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var received = new StringBuilder();

                    while (!received.ToString().Contains("\r\n\r\n"))
                    {
                        var read = await stream.ReadAsync(buffer, 0, buffer.Length);
                        if (read == 0) return;
                        received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    var bodyBytes = Encoding.UTF8.GetBytes(Body);
                    var head = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                    var headBytes = Encoding.ASCII.GetBytes(head);

                    Interlocked.Increment(ref _handled);
                    await stream.WriteAsync(headBytes, 0, headBytes.Length);
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
                    await stream.FlushAsync();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _listener.Stop();
            }
            catch
            {
            }
        }
    }

    private sealed class NullBroadcaster : IRealtimeBroadcaster
    {
        public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default) => Task.CompletedTask;

        public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default) => Task.CompletedTask;

        public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed record ProxyResult(int Status, string Body, IHeaderDictionary Headers)
    {
        public string Header(string name) => Headers[name].ToString();
    }

    private sealed class ProxyHarness : IAsyncDisposable
    {
        public const string InstanceA = "inst-a";
        public const string InstanceB = "inst-b";

        private readonly string _dbPath;
        private readonly ServiceProvider _provider;

        private ProxyHarness(
            string dbPath,
            ServiceProvider provider,
            MockUpstream mockA,
            MockUpstream mockB,
            TrafficRouterService router,
            InstanceCircuitBreaker breaker,
            InstanceMetricsTracker metrics)
        {
            _dbPath = dbPath;
            _provider = provider;
            MockA = mockA;
            MockB = mockB;
            Router = router;
            Breaker = breaker;
            Metrics = metrics;
        }

        public MockUpstream MockA { get; }

        public MockUpstream MockB { get; }

        public TrafficRouterService Router { get; }

        public InstanceCircuitBreaker Breaker { get; }

        public InstanceMetricsTracker Metrics { get; }

        public static async Task<ProxyHarness> CreateAsync()
        {
            var mockA = new MockUpstream("A");
            var mockB = new MockUpstream("B");
            var dbPath = Path.Combine(Path.GetTempPath(), $"orbit-proxy-tests-{Guid.NewGuid():N}.db");
            var connectionString = $"Data Source={dbPath};Pooling=False";

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<OrbitDbContext>(o => o.UseSqlite(connectionString));
            services.AddScoped<INodeRepository, NodeRepository>();
            services.AddScoped<IWorkloadRepository, WorkloadRepository>();
            services.AddScoped<IRoutingPolicyRepository, RoutingPolicyRepository>();
            var provider = services.BuildServiceProvider();

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
                await db.Database.EnsureCreatedAsync();
                await SeedAsync(db, mockA.Port, mockB.Port);
            }

            var breaker = new InstanceCircuitBreaker();
            var metrics = new InstanceMetricsTracker();
            var selector = new TrafficRouterSelector(new IRoutingStrategy[]
            {
                new RoundRobinRoutingStrategy(),
                new LeastConnectionsRoutingStrategy(),
                new InfrastructureAwareEwmaStrategy()
            });

            var router = new TrafficRouterService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                selector,
                breaker,
                metrics,
                new NullBroadcaster(),
                NullLogger<TrafficRouterService>.Instance);

            return new ProxyHarness(dbPath, provider, mockA, mockB, router, breaker, metrics);
        }

        private static async Task SeedAsync(OrbitDbContext db, int portA, int portB)
        {
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;

            foreach (var nodeId in new[] { "node-a", "node-b" })
            {
                await db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO worker_nodes
    (node_id, display_name, hostname, region, total_cpu_cores, total_ram_mb, status, last_seen_utc, last_rtt_ms, latest_cpu_percent, latest_used_ram_mb, registered_at_utc)
VALUES
    ({nodeId}, {nodeId}, {"localhost"}, {"local"}, {8}, {16384}, {"Online"}, {nowTicks}, {1.0}, {10.0}, {1024.0}, {nowTicks})");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO workload_specs
    (workload_id, name, runtime, artifact, arguments, health_path, replicas, min_cpu_cores, min_ram_mb, required_capabilities_json, exclusive_gpu, prefer_low_load, prefer_low_rtt, scheduling_strategy, created_at_utc)
VALUES
    ({"wl-echo"}, {"echo-app"}, {"process"}, {"orbit-demo-workload"}, {""}, {"/health"}, {2}, {1}, {64}, {"[]"}, {false}, {false}, {false}, {"ResourceAware"}, {nowTicks})");

            await InsertInstanceAsync(db, ProxyHarness.InstanceA, "node-a", portA, nowTicks);
            await InsertInstanceAsync(db, ProxyHarness.InstanceB, "node-b", portB, nowTicks);
        }

        private static Task<int> InsertInstanceAsync(OrbitDbContext db, string instanceId, string nodeId, int port, long nowTicks) =>
            db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO deployment_instances
    (instance_id, workload_id, node_id, status, host, port, process_id, message, created_at_utc, updated_at_utc)
VALUES
    ({instanceId}, {"wl-echo"}, {nodeId}, {"Running"}, {"127.0.0.1"}, {port}, {1000}, {""}, {nowTicks}, {nowTicks})");

        public async Task<ProxyResult> GetAsync(string path)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            var body = new MemoryStream();
            context.Response.Body = body;

            await Router.RouteAsync(context, "echo-app", path, CancellationToken.None);

            body.Position = 0;
            var text = await new StreamReader(body).ReadToEndAsync();
            return new ProxyResult(context.Response.StatusCode, text, context.Response.Headers);
        }

        public async ValueTask DisposeAsync()
        {
            Router.Dispose();
            MockA.Dispose();
            MockB.Dispose();
            await _provider.DisposeAsync();

            foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                try
                {
                    File.Delete(_dbPath + suffix);
                }
                catch
                {
                }
            }
        }
    }

    [Fact]
    public async Task RoundRobin_DistributesAcrossBothUpstreams_WithDiagnosticHeaders()
    {
        await using var harness = await ProxyHarness.CreateAsync();

        var results = new List<ProxyResult>();
        for (var i = 0; i < 6; i++)
            results.Add(await harness.GetAsync("ping"));

        Assert.Equal(3, harness.MockA.Handled);
        Assert.Equal(3, harness.MockB.Handled);

        foreach (var result in results)
        {
            Assert.Equal(200, result.Status);
            Assert.False(string.IsNullOrEmpty(result.Header("X-Orbit-Target-Node")));
            Assert.False(string.IsNullOrEmpty(result.Header("X-Orbit-Instance-Id")));
            Assert.Equal("RoundRobin", result.Header("X-Orbit-Strategy"));
            Assert.False(string.IsNullOrEmpty(result.Header("X-Orbit-Upstream-Ms")));
            Assert.Equal("0", result.Header("X-Orbit-Retries"));
        }

        Assert.Contains(results, r => r.Body == harness.MockA.Body);
        Assert.Contains(results, r => r.Body == harness.MockB.Body);
    }

    [Fact]
    public async Task DeadUpstream_FailsOverTransparently_TripsCircuitOpen_ZeroErrors()
    {
        await using var harness = await ProxyHarness.CreateAsync();
        harness.MockB.Dead = true;

        var results = new List<ProxyResult>();
        for (var i = 0; i < 10; i++)
            results.Add(await harness.GetAsync("ping"));

        Assert.Equal(10, results.Count(r => r.Status == 200));
        Assert.All(results, r => Assert.Equal(harness.MockA.Body, r.Body));
        Assert.Equal(10, harness.MockA.Handled);
        Assert.Equal(0, harness.MockB.Handled);

        Assert.Contains(results, r => r.Header("X-Orbit-Retries") == "1");
        Assert.Equal(CircuitState.Open, harness.Breaker.GetState(ProxyHarness.InstanceB));
        Assert.True(harness.Metrics.GetSnapshot(ProxyHarness.InstanceB).TotalErrors >= 3);

        var lastRetryIndex = results.FindLastIndex(r => r.Header("X-Orbit-Retries") == "1");
        Assert.True(lastRetryIndex < results.Count - 1);

        for (var i = lastRetryIndex + 1; i < results.Count; i++)
        {
            Assert.Equal("0", results[i].Header("X-Orbit-Retries"));
            Assert.Equal(ProxyHarness.InstanceA, results[i].Header("X-Orbit-Instance-Id"));
        }
    }
}
