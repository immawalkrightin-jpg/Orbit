using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orbit.Contracts.Loadout;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Routing;
using Orbit.Contracts.Workloads;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.ControlPlane.Modules.Routing;
using Orbit.ControlPlane.Modules.Workloads;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Routing;

public class TrafficPulseAndPreviewTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"orbit-pulse-{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;

    // ------------------------------------------------------------------
    // HARNESS (adapt to match the helpers used by existing Orbit.UnitTests):
    // DbContext / repository / entity names below are assumptions.
    // ------------------------------------------------------------------
    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OrbitDbContext>(o => o.UseSqlite($"Data Source={_dbPath};Pooling=False"));
        services.AddScoped<IWorkloadRepository, WorkloadRepository>();
        services.AddScoped<IRoutingPolicyRepository, RoutingPolicyRepository>();
        services.AddScoped<INodeRepository, NodeRepository>();
        _services = services.BuildServiceProvider();

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(_dbPath + suffix); } catch (IOException) { /* best effort */ }
        }
    }

    private async Task SeedNodeAsync(string nodeId, params string[] capabilities)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.Nodes.Add(new WorkerNode
        {
            NodeId = nodeId,
            DisplayName = nodeId,
            Hostname = nodeId,
            Region = "local",
            Status = NodeStatus.Online,
            TotalCpuCores = 8,
            TotalRamMb = 16384,
            LatestCpuPercent = 10,
            RegisteredAtUtc = now,
            LastSeenUtc = now,
            Capabilities = capabilities.Select(c => new NodeCapability
            {
                NodeId = nodeId,
                Key = c,
                Value = "true",
                IsSimulated = c == "gpu.cuda"
            }).ToList()
        });
        await db.SaveChangesAsync();
    }

    private sealed class FakeDispatcher : IWorkerCommandDispatcher
    {
        public bool IsNodeConnected(string nodeId) => true;

        public Task<bool> TrySendAsync<T>(string nodeId, Orbit.Contracts.Protocol.MessageType type, T payload, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class RecordingBroadcaster : IRealtimeBroadcaster
    {
        public ConcurrentQueue<TrafficPulseDto> Pulses { get; } = new();

        public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default) => Task.CompletedTask;

        public Task BroadcastTrafficPulseAsync(TrafficPulseDto pulse, CancellationToken ct = default)
        {
            Pulses.Enqueue(pulse);
            return Task.CompletedTask;
        }
    }

    private sealed class FlakyFirstHandler(string failingHost) : HttpMessageHandler
    {
        private int _failed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == failingHost && Interlocked.CompareExchange(ref _failed, 1, 0) == 0)
                throw new HttpRequestException("simulated first-request failure");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    // ------------------------------------------------------------------
    // Test 1
    // ------------------------------------------------------------------
    [Fact]
    public async Task PreviewPlacement_EvaluatesLiveCapacityAndLeases_WithoutMutatingDatabase()
    {
        await SeedNodeAsync("worker-a-general", "runtime.process");
        await SeedNodeAsync("worker-b-gpu", "runtime.process", "gpu.cuda");

        await using var scope = _services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var repo = sp.GetRequiredService<IWorkloadRepository>();
        var db = sp.GetRequiredService<OrbitDbContext>();

        var orchestrator = new DeploymentOrchestrator(
            repo,
            new WorkloadScheduler([new FirstFitStrategy(), new ResourceAwareStrategy()]),
            new FakeDispatcher(),
            new RecordingBroadcaster(),
            Options.Create(new TcpGatewayOptions()),
            NullLogger<DeploymentOrchestrator>.Instance);

        var gpuWorkload = new WorkloadSpec
        {
            WorkloadId = Guid.NewGuid().ToString("N"),
            Name = "gpu-job",
            Runtime = "process",
            Artifact = "gpu-job.exe",
            HealthPath = "/health",
            Replicas = 1,
            MinCpuCores = 1,
            MinRamMb = 256,
            ExclusiveGpu = true,
            PreferLowLoad = true,
            PreferLowRtt = true,
            SchedulingStrategy = "ResourceAware",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        gpuWorkload.SetRequiredCapabilities(["gpu.cuda"]);
        await repo.CreateWorkloadAsync(gpuWorkload, CancellationToken.None);

        var deploy = await orchestrator.DeployAsync(gpuWorkload.WorkloadId, null, CancellationToken.None);
        Assert.NotNull(deploy);
        Assert.True(deploy!.Succeeded, deploy.Message);
        Assert.Equal("worker-b-gpu", deploy.Decision.SelectedNodeId);

        var decisionsBefore = await db.PlacementDecisions.CountAsync();
        var deploymentsBefore = await db.Deployments.CountAsync();
        var leasesBefore = await db.Leases.CountAsync();

        var (leasedDecision, leasedError, leasedStatus) = await orchestrator.PreviewPlacementAsync(
            new PreviewPlacementRequest(WorkloadId: gpuWorkload.WorkloadId), CancellationToken.None);

        Assert.Equal(200, leasedStatus);
        Assert.Null(leasedError);
        Assert.NotNull(leasedDecision);
        Assert.False(leasedDecision!.Succeeded);
        var gpuEval = Assert.Single(leasedDecision.Evaluations, e => e.NodeId == "worker-b-gpu");
        Assert.Contains(gpuEval.RejectionReasons, r => r.Contains("Exclusive GPU is already leased"));

        var (adHocDecision, adHocError, adHocStatus) = await orchestrator.PreviewPlacementAsync(
            new PreviewPlacementRequest(Runtime: "process", MinCpuCores: 1, MinRamMb: 256, ExclusiveGpu: false),
            CancellationToken.None);

        Assert.Equal(200, adHocStatus);
        Assert.Null(adHocError);
        Assert.NotNull(adHocDecision);
        Assert.True(adHocDecision!.Succeeded);
        Assert.NotNull(adHocDecision.SelectedNodeId);

        Assert.Equal(decisionsBefore, await db.PlacementDecisions.CountAsync());
        Assert.Equal(deploymentsBefore, await db.Deployments.CountAsync());
        Assert.Equal(leasesBefore, await db.Leases.CountAsync());
    }

    // ------------------------------------------------------------------
    // Test 2
    // ------------------------------------------------------------------
    [Fact]
    public async Task TrafficRouter_EmitsAggregatedTrafficPulses_WithRetriesAndTrailingFlush()
    {
        await SeedNodeAsync("worker-a", "runtime.process");
        await SeedNodeAsync("worker-c", "runtime.process");

        var workloadId = Guid.NewGuid().ToString("N");
        await using (var seedScope = _services.CreateAsyncScope())
        {
            var repo = seedScope.ServiceProvider.GetRequiredService<IWorkloadRepository>();
            await repo.CreateWorkloadAsync(new WorkloadSpec
            {
                WorkloadId = workloadId,
                Name = "pulse-web",
                Runtime = "process",
                Artifact = "web.exe",
                HealthPath = "/health",
                Replicas = 2,
                MinCpuCores = 1,
                MinRamMb = 256,
                SchedulingStrategy = "ResourceAware",
                CreatedAtUtc = DateTimeOffset.UtcNow
            }, CancellationToken.None);

            var db = seedScope.ServiceProvider.GetRequiredService<OrbitDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Deployments.Add(new DeploymentInstance
            {
                InstanceId = "inst-1", WorkloadId = workloadId, NodeId = "worker-a",
                Status = DeploymentStatus.Running, Host = "10.0.0.1", Port = 8080,
                Message = "running", CreatedAtUtc = now, UpdatedAtUtc = now
            });
            db.Deployments.Add(new DeploymentInstance
            {
                InstanceId = "inst-2", WorkloadId = workloadId, NodeId = "worker-c",
                Status = DeploymentStatus.Running, Host = "10.0.0.2", Port = 8080,
                Message = "running", CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        var broadcaster = new RecordingBroadcaster();
        var metrics = new InstanceMetricsTracker();
        using var router = new TrafficRouterService(
            _services.GetRequiredService<IServiceScopeFactory>(),
            new TrafficRouterSelector([new RoundRobinRoutingStrategy(), new LeastConnectionsRoutingStrategy(), new InfrastructureAwareEwmaStrategy()]),
            new InstanceCircuitBreaker(),
            metrics,
            broadcaster,
            NullLogger<TrafficRouterService>.Instance,
            new FlakyFirstHandler("10.0.0.1"),
            broadcastInterval: TimeSpan.FromMilliseconds(40));

        for (var i = 0; i < 8; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = HttpMethods.Get;
            ctx.Response.Body = new MemoryStream();
            await router.RouteAsync(ctx, "pulse-web", "ping", CancellationToken.None);
            Assert.Equal(200, ctx.Response.StatusCode);
        }

        await Task.Delay(150);

        var pulses = broadcaster.Pulses.ToList();
        Assert.Equal(8, pulses.Sum(p => p.RequestCount));
        Assert.True(pulses.Count < 8, $"Expected aggregation, got {pulses.Count} pulses.");
        Assert.True(pulses.Sum(p => p.RetryCount) >= 1);
        Assert.All(pulses, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.WorkloadName));
            Assert.False(string.IsNullOrWhiteSpace(p.NodeId));
            Assert.False(string.IsNullOrWhiteSpace(p.InstanceId));
            Assert.True(p.AvgLatencyMs >= 0);
        });
    }
}
