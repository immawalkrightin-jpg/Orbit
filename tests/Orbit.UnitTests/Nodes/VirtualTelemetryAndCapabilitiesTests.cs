using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Nodes;
using Orbit.Infrastructure.Persistence;
using Orbit.WorkerAgent.Telemetry;
using Xunit;

namespace Orbit.UnitTests.Nodes;

public class VirtualTelemetryAndCapabilitiesTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"orbit-virtual-tests-{Guid.NewGuid():N}.db");

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { /* best effort cleanup */ }
        }
        return Task.CompletedTask;
    }

    private OrbitDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<OrbitDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;
        return new OrbitDbContext(options);
    }

    [Fact]
    public void VirtualResourceSampler_TracksEachNodeIndependentlyOfHost()
    {
        var idle = new VirtualResourceSampler("worker-a", 8, 16384, () => (0, 0, 0L)).Sample();
        var loaded = new VirtualResourceSampler("worker-b", 8, 16384, () => (1, 4, 8192L)).Sample();

        Assert.True(idle.CpuUsagePercent < 15.0, $"idle CPU was {idle.CpuUsagePercent}");
        Assert.True(idle.UsedRamMb < 3000, $"idle RAM was {idle.UsedRamMb}");

        Assert.True(loaded.CpuUsagePercent > 35.0, $"loaded CPU was {loaded.CpuUsagePercent}");
        Assert.True(loaded.UsedRamMb >= 8192, $"loaded RAM was {loaded.UsedRamMb}");

        Assert.Equal(8, idle.TotalCpuCores);
        Assert.Equal(16384, idle.TotalRamMb);
        Assert.Equal(8, loaded.TotalCpuCores);
        Assert.Equal(16384, loaded.TotalRamMb);
        Assert.Equal(idle.TotalRamMb - idle.UsedRamMb, idle.AvailableRamMb);
        Assert.Equal(loaded.TotalRamMb - loaded.UsedRamMb, loaded.AvailableRamMb);
    }

    [Fact]
    public async Task NodeRepository_UpdateCapabilitiesAsync_ReplacesAndReturnsUpdatedCapabilities()
    {
        var now = DateTimeOffset.UtcNow;

        await using (var seedDb = CreateDb())
        {
            await seedDb.Database.EnsureCreatedAsync();
            var seedRepo = new NodeRepository(seedDb);
            await seedRepo.UpsertNodeAsync(
                new WorkerNode
                {
                    NodeId = "worker-a",
                    DisplayName = "Worker A",
                    Hostname = "worker-a.local",
                    Region = "lab",
                    Status = NodeStatus.Online,
                    TotalCpuCores = 8,
                    TotalRamMb = 16384,
                    RegisteredAtUtc = now,
                    LastSeenUtc = now
                },
                [new NodeCapability { NodeId = "worker-a", Key = "runtime.process", Value = "native", IsSimulated = false }],
                CancellationToken.None);
        }

        await using var db = CreateDb();
        var repo = new NodeRepository(db);

        var updated = await repo.UpdateCapabilitiesAsync("worker-a",
        [
            new NodeCapability { NodeId = "worker-a", Key = "runtime.process", Value = "native", IsSimulated = false },
            new NodeCapability { NodeId = "worker-a", Key = "gpu.cuda", Value = "true", IsSimulated = true },
            new NodeCapability { NodeId = "worker-a", Key = "video.hw_encode", Value = "true", IsSimulated = false }
        ], CancellationToken.None);

        Assert.NotNull(updated);
        Assert.Equal(3, updated!.Capabilities.Count);
        Assert.Contains(updated.Capabilities, c => c.Key == "gpu.cuda" && c.IsSimulated);
        Assert.Contains(updated.Capabilities, c => c.Key == "video.hw_encode" && !c.IsSimulated);

        var all = await repo.GetAllNodesAsync(CancellationToken.None);
        var fresh = Assert.Single(all, n => n.NodeId == "worker-a");
        Assert.Equal(3, fresh.Capabilities.Count);
        Assert.Equal(
            new[] { "gpu.cuda", "runtime.process", "video.hw_encode" },
            fresh.Capabilities.Select(c => c.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());

        var missing = await repo.UpdateCapabilitiesAsync("missing",
            [new NodeCapability { NodeId = "missing", Key = "runtime.process", Value = "native" }], CancellationToken.None);
        Assert.Null(missing);
    }
}
