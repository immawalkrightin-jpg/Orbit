using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.ControlPlane.Modules.Workloads;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Protocol;
using Orbit.Contracts.Workloads;
using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Workloads;

public class DeploymentOrchestratorTests : IAsyncLifetime
{
    private const string NodeId = "node-1";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"orbit-orch-{Guid.NewGuid():N}.db");
    private OrbitDbContext _db = null!;
    private IWorkloadRepository _repo = null!;
    private readonly RecordingDispatcher _dispatcher = new();
    private readonly RecordingBroadcaster _broadcaster = new();
    private DeploymentOrchestrator _orchestrator = null!;

    public async Task InitializeAsync()
    {
        var dbOptions = new DbContextOptionsBuilder<OrbitDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;
        _db = new OrbitDbContext(dbOptions);
        await _db.Database.EnsureCreatedAsync();

        _repo = new WorkloadRepository(_db);
        var scheduler = new WorkloadScheduler(new ISchedulingStrategy[] { new FirstFitStrategy(), new ResourceAwareStrategy() });
        _orchestrator = new DeploymentOrchestrator(
            _repo, scheduler, _dispatcher, _broadcaster,
            Options.Create(new TcpGatewayOptions()), NullLogger<DeploymentOrchestrator>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch (IOException) { }
    }

    [Fact]
    public async Task Deploy_SchedulesNode_PersistsDecision_AcquiresLease_Dispatches_AndMarksStarting()
    {
        await AddNodeAsync(cpu: 4, ramMb: 8192);
        var spec = await AddWorkloadAsync(minCpu: 2, minRamMb: 512);
        _dispatcher.Connected = true;

        var result = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(NodeId, result.Decision.SelectedNodeId);
        Assert.NotNull(result.Instance);
        Assert.Equal("Starting", result.Instance.Status);

        var decisions = (await _repo.GetDecisionsForWorkloadAsync(spec.WorkloadId, 10, default)).ToList();
        Assert.Single(decisions);
        Assert.True(decisions[0].Succeeded);

        var stored = await _repo.GetDeploymentAsync(result.Instance.InstanceId, default);
        Assert.NotNull(stored);
        Assert.Equal(DeploymentStatus.Starting, stored.Status);
        Assert.NotNull(stored.Lease);
        Assert.True(stored.Lease.IsActive);

        var sent = Assert.Single(_dispatcher.Sent);
        Assert.Equal(NodeId, sent.NodeId);
        Assert.Equal(MessageType.DeployWorkload, sent.Type);
        var payload = Assert.IsType<DeployWorkloadPayload>(sent.Payload);
        Assert.Equal(result.Instance.InstanceId, payload.InstanceId);
        Assert.Equal(spec.WorkloadId, payload.WorkloadId);

        Assert.Contains(_broadcaster.Deployments, d => d.InstanceId == result.Instance.InstanceId && d.Status == "Starting");
    }

    [Fact]
    public async Task Deploy_WhenWorkerNotConnected_FailsInstance_AndReleasesLease()
    {
        // The node exactly fits the workload, so a second deploy only succeeds if the lease was released.
        await AddNodeAsync(cpu: 2, ramMb: 4096);
        var spec = await AddWorkloadAsync(minCpu: 2, minRamMb: 1024);
        _dispatcher.Connected = false;

        var first = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);

        Assert.NotNull(first);
        Assert.False(first.Succeeded);
        Assert.NotNull(first.Instance);
        Assert.Equal("Failed", first.Instance.Status);

        var stored = await _repo.GetDeploymentAsync(first.Instance.InstanceId, default);
        Assert.NotNull(stored);
        Assert.Equal(DeploymentStatus.Failed, stored.Status);
        Assert.True(stored.Lease is null || !stored.Lease.IsActive);
        Assert.Contains(_broadcaster.Deployments, d => d.InstanceId == first.Instance.InstanceId && d.Status == "Failed");

        _dispatcher.Connected = true;
        var second = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);

        Assert.NotNull(second);
        Assert.True(second.Succeeded, second.Message);
    }

    [Fact]
    public async Task Stop_WhenConnected_SendsStopAndMarksStopping()
    {
        await AddNodeAsync(cpu: 4, ramMb: 8192);
        var spec = await AddWorkloadAsync(minCpu: 1, minRamMb: 256);
        _dispatcher.Connected = true;
        var deployed = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);
        Assert.NotNull(deployed?.Instance);
        _dispatcher.Sent.Clear();

        var dto = await _orchestrator.StopAsync(deployed.Instance!.InstanceId, "test", default);

        Assert.NotNull(dto);
        Assert.Equal("Stopping", dto.Status);
        var sent = Assert.Single(_dispatcher.Sent);
        Assert.Equal(MessageType.StopWorkload, sent.Type);
        var payload = Assert.IsType<StopWorkloadPayload>(sent.Payload);
        Assert.Equal(deployed.Instance.InstanceId, payload.InstanceId);
        Assert.Equal("test", payload.Reason);
    }

    [Fact]
    public async Task Stop_WhenDisconnected_MarksStopped_AndReleasesLease()
    {
        await AddNodeAsync(cpu: 4, ramMb: 8192);
        var spec = await AddWorkloadAsync(minCpu: 1, minRamMb: 256);
        _dispatcher.Connected = true;
        var deployed = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);
        Assert.NotNull(deployed?.Instance);
        _dispatcher.Connected = false;

        var dto = await _orchestrator.StopAsync(deployed.Instance!.InstanceId, "test", default);

        Assert.NotNull(dto);
        Assert.Equal("Stopped", dto.Status);
        var stored = await _repo.GetDeploymentAsync(deployed.Instance.InstanceId, default);
        Assert.NotNull(stored);
        Assert.Equal(DeploymentStatus.Stopped, stored.Status);
        Assert.True(stored.Lease is null || !stored.Lease.IsActive);
        Assert.Contains(_broadcaster.Deployments, d => d.InstanceId == dto.InstanceId && d.Status == "Stopped");
    }

    [Fact]
    public async Task Deploy_WithNoEligibleNode_PersistsFailedDecision_AndCreatesNoInstances()
    {
        await AddNodeAsync(cpu: 2, ramMb: 2048);
        var spec = await AddWorkloadAsync(minCpu: 64, minRamMb: 512);
        _dispatcher.Connected = true;

        var result = await _orchestrator.DeployAsync(spec.WorkloadId, null, default);

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Null(result.Instance);
        Assert.Null(result.Decision.SelectedNodeId);
        Assert.Contains(result.Decision.Evaluations, e => !e.Eligible && e.RejectionReasons.Count > 0);

        var decisions = (await _repo.GetDecisionsForWorkloadAsync(spec.WorkloadId, 10, default)).ToList();
        var decision = Assert.Single(decisions);
        Assert.False(decision.Succeeded);

        Assert.Empty(await _repo.GetDeploymentsAsync(spec.WorkloadId, default));
        Assert.Empty(_dispatcher.Sent);
        Assert.Empty(_broadcaster.Deployments);
    }

    private async Task AddNodeAsync(int cpu, long ramMb)
    {
        var now = DateTimeOffset.UtcNow;
        _db.Set<WorkerNode>().Add(new WorkerNode
        {
            NodeId = NodeId,
            DisplayName = "Test node",
            Hostname = "test-host",
            Region = "test",
            TotalCpuCores = cpu,
            TotalRamMb = ramMb,
            Status = NodeStatus.Online,
            LastSeenUtc = now,
            RegisteredAtUtc = now,
            Capabilities = [new NodeCapability { NodeId = NodeId, Key = "runtime.process", Value = "native", IsSimulated = false }]
        });
        await _db.SaveChangesAsync();
    }

    private async Task<WorkloadSpec> AddWorkloadAsync(int minCpu, long minRamMb)
    {
        var spec = new WorkloadSpec
        {
            WorkloadId = Guid.NewGuid().ToString("N"),
            Name = $"wl-{Guid.NewGuid():N}",
            Runtime = "process",
            Artifact = "worker.exe",
            Arguments = null,
            HealthPath = "/health",
            Replicas = 1,
            MinCpuCores = minCpu,
            MinRamMb = minRamMb,
            ExclusiveGpu = false,
            PreferLowLoad = false,
            PreferLowRtt = false,
            SchedulingStrategy = "ResourceAware",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        spec.SetRequiredCapabilities([]);
        await _repo.CreateWorkloadAsync(spec, default);
        return spec;
    }

    private sealed class RecordingDispatcher : IWorkerCommandDispatcher
    {
        public bool Connected { get; set; }
        public List<(string NodeId, MessageType Type, object? Payload)> Sent { get; } = [];

        public Task<bool> TrySendAsync<T>(string nodeId, MessageType type, T payload, CancellationToken ct = default)
        {
            if (!Connected) return Task.FromResult(false);
            Sent.Add((nodeId, type, payload));
            return Task.FromResult(true);
        }

        public bool IsNodeConnected(string nodeId) => Connected;
    }

    private sealed class RecordingBroadcaster : IRealtimeBroadcaster
    {
        public List<DeploymentInstanceDto> Deployments { get; } = [];

        public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default) => Task.CompletedTask;

        public Task BroadcastDeploymentUpdatedAsync(DeploymentInstanceDto instance, CancellationToken ct = default)
        {
            Deployments.Add(instance);
            return Task.CompletedTask;
        }
    }
}
