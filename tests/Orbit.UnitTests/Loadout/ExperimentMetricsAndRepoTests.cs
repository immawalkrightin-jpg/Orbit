using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Experiments;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Loadout;

public class ExperimentMetricsAndRepoTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static ExperimentSample Sample(
        double latencyMs, bool ok = true, string? node = null, int offsetMs = 0, string experimentId = "exp-1") => new()
    {
        ExperimentId = experimentId,
        CapturedAtUtc = T0.AddMilliseconds(offsetMs),
        NodeId = node,
        LatencyMs = latencyMs,
        Succeeded = ok,
        HttpStatusCode = ok ? 200 : 502,
        TargetRps = 10,
        Concurrency = 2
    };

    [Fact]
    public void Metrics_EmptySamples_ReturnsCleanZeroesAndNulls()
    {
        var m = ExperimentMetricsCalculator.Compute([], 10);

        Assert.Equal(0, m.TotalRequests);
        Assert.Equal(0, m.SucceededRequests);
        Assert.Equal(0, m.FailedRequests);
        Assert.Equal(0.0, m.ErrorRatePercent);
        Assert.Equal(0.0, m.AchievedRps);
        Assert.Null(m.AvgLatencyMs);
        Assert.Null(m.P50LatencyMs);
        Assert.Null(m.P95LatencyMs);
        Assert.Null(m.P99LatencyMs);
        Assert.Null(m.NodeImbalanceStdDev);
        Assert.Empty(m.NodeBreakdown);
    }

    [Fact]
    public void Metrics_PercentilesAndErrorRate_MatchExpectedValues()
    {
        // 1..100 ms, shuffled order; 10 of 100 failed.
        var samples = Enumerable.Range(1, 100)
            .OrderBy(i => (i * 37) % 101)
            .Select(i => Sample(i, ok: i % 10 != 0))
            .ToList();

        var m = ExperimentMetricsCalculator.Compute(samples, 20);

        Assert.Equal(100, m.TotalRequests);
        Assert.Equal(90, m.SucceededRequests);
        Assert.Equal(10, m.FailedRequests);
        Assert.Equal(10.0, m.ErrorRatePercent);
        Assert.Equal(5.0, m.AchievedRps);
        Assert.Equal(50.5, m.AvgLatencyMs);
        Assert.Equal(50.0, m.P50LatencyMs);
        Assert.Equal(95.0, m.P95LatencyMs);
        Assert.Equal(99.0, m.P99LatencyMs);
        Assert.Null(m.NodeImbalanceStdDev); // no routed samples
        Assert.Empty(m.NodeBreakdown);

        Assert.Equal(0.0, ExperimentMetricsCalculator.Compute(samples, 0).AchievedRps);
    }

    [Fact]
    public void Metrics_NodeImbalanceStdDev_ZeroWhenBalanced_PositiveWhenSkewed()
    {
        var balanced = Enumerable.Range(0, 50).Select(i => Sample(10, node: "node-a", offsetMs: i))
            .Concat(Enumerable.Range(0, 50).Select(i => Sample(20, node: "node-b", offsetMs: i)))
            .ToList();
        var skewed = Enumerable.Range(0, 90).Select(i => Sample(10, node: "node-b", offsetMs: i))
            .Concat(Enumerable.Range(0, 10).Select(i => Sample(30, ok: false, node: "node-a", offsetMs: i)))
            .ToList();
        var single = Enumerable.Range(0, 5).Select(i => Sample(10, node: "node-a", offsetMs: i)).ToList();

        var b = ExperimentMetricsCalculator.Compute(balanced, 10);
        var s = ExperimentMetricsCalculator.Compute(skewed, 10);
        var one = ExperimentMetricsCalculator.Compute(single, 10);

        Assert.Equal(0.0, b.NodeImbalanceStdDev);
        Assert.Equal(40.0, s.NodeImbalanceStdDev);
        Assert.Equal(0.0, one.NodeImbalanceStdDev);

        // Breakdown is ordered by NodeId ascending and carries per-node stats.
        Assert.Equal(new[] { "node-a", "node-b" }, s.NodeBreakdown.Select(n => n.NodeId).ToArray());
        Assert.Equal(10, s.NodeBreakdown[0].Requests);
        Assert.Equal(10, s.NodeBreakdown[0].Errors);
        Assert.Equal(30.0, s.NodeBreakdown[0].AvgLatencyMs);
        Assert.Equal(90, s.NodeBreakdown[1].Requests);
        Assert.Equal(0, s.NodeBreakdown[1].Errors);
    }

    [Fact]
    public void CsvFormatter_ProducesInvariantHeaderAndEscapedRows()
    {
        var run = new ExperimentRun
        {
            ExperimentId = "exp-1",
            Name = "csv",
            WorkloadId = "wl-1",
            WorkloadName = "My \"quoted\", workload",
            SchedulingStrategy = "ResourceAware",
            RoutingStrategy = "RoundRobin"
        };
        var sample = Sample(12.5, node: "node,1", offsetMs: 0);
        sample.InstanceId = "inst-1";
        sample.NodeCpuPercent = 33.25;
        sample.NodeUsedRamMb = 2048;
        sample.NodeRttMs = 1.5;
        sample.UpstreamMs = 10.75;
        sample.Retries = 1;

        var previous = CultureInfo.CurrentCulture;
        string csv;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // comma decimals must NOT leak
            csv = ExperimentCsvFormatter.Format(run, [sample]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal(
            "experiment_id,workload_name,scheduling_strategy,routing_strategy,captured_at_utc,node_id,instance_id,node_cpu_percent,node_used_ram_mb,node_rtt_ms,target_rps,concurrency,latency_ms,upstream_ms,http_status_code,retries,succeeded",
            lines[0]);

        var row = lines[1];
        Assert.StartsWith("exp-1,\"My \"\"quoted\"\", workload\",ResourceAware,RoundRobin,", row);
        Assert.Contains(",\"node,1\",inst-1,", row);
        Assert.Contains(",33.25,2048,1.5,10,2,12.5,10.75,200,1,1", row);
        Assert.Contains("2026-01-01T00:00:00", row);
    }

    [Fact]
    public async Task ExperimentRepository_BatchInsertsSamples_AndSupportsCompareLookup()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"orbit-loadout-{Guid.NewGuid():N}.db");
        var connection = $"Data Source={dbPath};Pooling=False";
        var options = new DbContextOptionsBuilder<OrbitDbContext>().UseSqlite(connection).Options;

        try
        {
            await using (var setup = new OrbitDbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();

                // Seed the parent workload with raw SQL (all mapped columns) so the FK is satisfied.
                await setup.Database.ExecuteSqlRawAsync(
                    "INSERT INTO workload_specs (workload_id, name, runtime, artifact, arguments, health_path, replicas, " +
                    "min_cpu_cores, min_ram_mb, required_capabilities_json, exclusive_gpu, prefer_low_load, prefer_low_rtt, " +
                    $"scheduling_strategy, created_at_utc) VALUES ('wl-1','seed-workload','dotnet','app.dll','','/health',1,1,64,'[]',0,0,0,'ResourceAware',{T0.UtcTicks})");
            }

            await using var db = new OrbitDbContext(options);
            IExperimentRepository repo = new ExperimentRepository(db);

            ExperimentRun NewRun(string id, int startOffsetMin) => new()
            {
                ExperimentId = id,
                Name = id,
                WorkloadId = "wl-1",
                WorkloadName = "seed-workload",
                TargetRps = 10,
                Concurrency = 2,
                DurationSeconds = 30,
                Status = ExperimentStatus.Running,
                StartedAtUtc = T0.AddMinutes(startOffsetMin)
            };

            await repo.CreateRunAsync(NewRun("exp-a", 0));
            await repo.CreateRunAsync(NewRun("exp-b", 5));

            await repo.AddSamplesBatchAsync([]); // empty batch is a no-op

            // Inserted in reverse chronological order; reads must come back chronological.
            var batch = Enumerable.Range(0, 150)
                .Select(i => Sample(i + 1, ok: i % 25 != 0, node: i % 2 == 0 ? "node-a" : "node-b",
                    offsetMs: (149 - i) * 10, experimentId: "exp-a"))
                .ToList();
            await repo.AddSamplesBatchAsync(batch);

            var samples = await repo.GetSamplesAsync("exp-a");
            Assert.Equal(150, samples.Count);
            Assert.True(samples.Zip(samples.Skip(1), (x, y) => x.CapturedAtUtc <= y.CapturedAtUtc).All(ok => ok));
            Assert.All(samples, s => Assert.True(s.Id > 0));
            Assert.Empty(await repo.GetSamplesAsync("exp-b"));

            var both = await repo.GetRunsByIdsAsync(["exp-a", "exp-b", "missing"]);
            Assert.Equal(2, both.Count);
            Assert.Equal(new[] { "exp-b", "exp-a" }, both.Select(r => r.ExperimentId).ToArray()); // newest first

            var listed = await repo.GetRunsAsync("wl-1");
            Assert.Equal(2, listed.Count);
            Assert.Equal("exp-b", listed[0].ExperimentId);

            // Finish a run: persist computed summary + status.
            var metrics = ExperimentMetricsCalculator.Compute(samples, 30);
            var run = (await repo.GetRunAsync("exp-a"))!;
            run.Status = ExperimentStatus.Completed;
            run.CompletedAtUtc = T0.AddMinutes(1);
            run.TotalRequests = metrics.TotalRequests;
            run.P95LatencyMs = metrics.P95LatencyMs;
            await repo.UpdateRunAsync(run);

            var reloaded = (await repo.GetRunAsync("exp-a"))!;
            Assert.Equal(ExperimentStatus.Completed, reloaded.Status);
            Assert.Equal(150, reloaded.TotalRequests);
            Assert.Equal(metrics.P95LatencyMs, reloaded.P95LatencyMs);

            Assert.True(await repo.DeleteRunAsync("exp-a"));
            Assert.Null(await repo.GetRunAsync("exp-a"));
            Assert.Empty(await repo.GetSamplesAsync("exp-a"));
            Assert.False(await repo.DeleteRunAsync("exp-a"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                try { File.Delete(dbPath + suffix); } catch { /* best effort */ }
            }
        }
    }
}
