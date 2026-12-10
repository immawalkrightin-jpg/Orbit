using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Nodes;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Workloads;

/// <summary>
/// Exercises WorkloadRepository against a real SQLite file with independent DbContexts,
/// mirroring concurrent scoped requests in the Control Plane.
/// </summary>
public sealed class AtomicLeaseTests : IAsyncLifetime
{
    private const string GpuNodeId = "worker-b-gpu";
    private static readonly TimeSpan LeaseTtl = TimeSpan.FromMinutes(5);

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"orbit-lease-tests-{Guid.NewGuid():N}.db");
    private WorkloadSpec _gpuWorkload = null!;
    private WorkloadSpec _cpuHeavyWorkload = null!;

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        var now = DateTimeOffset.UtcNow;
        var node = new WorkerNode
        {
            NodeId = GpuNodeId,
            DisplayName = "Worker B (GPU)",
            Hostname = "worker-b",
            Region = "local",
            TotalCpuCores = 4,
            TotalRamMb = 8192,
            Status = NodeStatus.Online,
            LastSeenUtc = now,
            RegisteredAtUtc = now,
        };
        node.Capabilities.Add(new NodeCapability { NodeId = GpuNodeId, Key = "runtime.process", Value = "true" });
        node.Capabilities.Add(new NodeCapability { NodeId = GpuNodeId, Key = "gpu.cuda", Value = "12.4", IsSimulated = true });
        db.Nodes.Add(node);

        _gpuWorkload = new WorkloadSpec
        {
            WorkloadId = "wl-gpu-trainer",
            Name = "gpu-trainer",
            Artifact = "workloads/gpu-trainer",
            MinCpuCores = 1,
            MinRamMb = 1024,
            ExclusiveGpu = true,
            CreatedAtUtc = now,
        };
        _cpuHeavyWorkload = new WorkloadSpec
        {
            WorkloadId = "wl-cpu-heavy",
            Name = "cpu-heavy",
            Artifact = "workloads/cpu-heavy",
            MinCpuCores = 3,
            MinRamMb = 512,
            CreatedAtUtc = now,
        };
        db.Workloads.AddRange(_gpuWorkload, _cpuHeavyWorkload);

        await db.SaveChangesAsync();
    }

    public Task DisposeAsync()
    {
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { /* best effort temp cleanup */ }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ConcurrentExclusiveGpuLeases_ExactlyOneWins_AndReleaseAllowsReacquire()
    {
        var results = await Task.WhenAll(
            Task.Run(() => AcquireAsync(_gpuWorkload)),
            Task.Run(() => AcquireAsync(_gpuWorkload)));

        Assert.Single(results, r => r.Succeeded);
        var winner = results.Single(r => r.Succeeded);
        var loser = results.Single(r => !r.Succeeded);

        Assert.Equal("Lease acquired", winner.Reason);
        Assert.NotNull(winner.Instance);
        Assert.Equal(DeploymentStatus.Pending, winner.Instance!.Status);
        Assert.Equal(GpuNodeId, winner.Instance.NodeId);
        Assert.NotNull(winner.Instance.Lease);
        Assert.True(winner.Instance.Lease!.ExclusiveGpu);

        Assert.Null(loser.Instance);
        Assert.Contains("Exclusive GPU is already leased", loser.Reason);
        Assert.Equal(1, await CountActiveLeasesAsync());
        Assert.Equal(1, await CountInstancesAsync());

        // Release, then the GPU is free again.
        await using (var db = NewContext())
            Assert.True(await new WorkloadRepository(db).ReleaseLeaseForInstanceAsync(winner.Instance.InstanceId));
        Assert.Equal(0, await CountActiveLeasesAsync());

        var again = await AcquireAsync(_gpuWorkload);
        Assert.True(again.Succeeded, again.Reason);
        Assert.NotEqual(winner.Instance.InstanceId, again.Instance!.InstanceId);
        Assert.Equal(1, await CountActiveLeasesAsync());
    }

    [Fact]
    public async Task ConcurrentCpuLeases_SecondSeesReservedCapacity()
    {
        // 4 cores, each request needs 3: only one fits.
        var results = await Task.WhenAll(
            Task.Run(() => AcquireAsync(_cpuHeavyWorkload)),
            Task.Run(() => AcquireAsync(_cpuHeavyWorkload)));

        Assert.Single(results, r => r.Succeeded);
        Assert.Contains("Insufficient free CPU cores (need 3, available 1)", results.Single(r => !r.Succeeded).Reason);
        Assert.Equal(1, await CountActiveLeasesAsync());
    }

    [Fact]
    public async Task ExpiredLeases_AreDeactivated_AndFreeCapacity()
    {
        var first = await AcquireAsync(_gpuWorkload);
        Assert.True(first.Succeeded, first.Reason);

        await using (var db = NewContext())
        {
            var expired = await new WorkloadRepository(db).ExpireStaleLeasesAsync(DateTimeOffset.UtcNow + LeaseTtl + TimeSpan.FromSeconds(1));
            Assert.Equal(new[] { first.Instance!.InstanceId }, expired);
        }

        Assert.Equal(0, await CountActiveLeasesAsync());
        Assert.True((await AcquireAsync(_gpuWorkload)).Succeeded);
    }

    // ---------------- Helpers ----------------

    private OrbitDbContext NewContext() => new(
        new DbContextOptionsBuilder<OrbitDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options);

    private async Task<(bool Succeeded, DeploymentInstance? Instance, string Reason)> AcquireAsync(WorkloadSpec spec)
    {
        await using var db = NewContext();
        return await new WorkloadRepository(db).TryAcquireLeaseAndCreateInstanceAsync(spec, GpuNodeId, LeaseTtl, CancellationToken.None);
    }

    private async Task<int> CountActiveLeasesAsync()
    {
        await using var db = NewContext();
        return await db.Leases.CountAsync(l => l.IsActive);
    }

    private async Task<int> CountInstancesAsync()
    {
        await using var db = NewContext();
        return await db.Deployments.CountAsync();
    }
}
