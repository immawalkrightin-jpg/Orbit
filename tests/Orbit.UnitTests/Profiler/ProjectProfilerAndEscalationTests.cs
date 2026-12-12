using Orbit.Contracts.Profiler;
using Orbit.ControlPlane.Modules.Profiler;
using Orbit.Domain.Nodes;
using Orbit.Domain.Profiler;
using Orbit.Domain.Scheduling;
using Xunit;

namespace Orbit.UnitTests.Profiler;

public class ProjectProfilerAndEscalationTests
{
    [Fact]
    public async Task Analyze_LocalFolderWithHeavyGlbAndTorch_Ranks3DAndAiFactorsAndRequiresGpu()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"orbit-profiler-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "assets"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "package.json"), """{"dependencies":{"three":"^0.170.0"}}""");
            await File.WriteAllTextAsync(Path.Combine(dir, "requirements.txt"), "torch\nfastapi\n");
            await using (var glb = new FileStream(Path.Combine(dir, "assets", "hero.glb"), FileMode.Create))
            {
                glb.SetLength(12L * 1024 * 1024);
            }

            var scanner = new ProjectSourceScanner();
            var (input, error, status) = await scanner.ScanAsync(new AnalyzeProjectRequest("local", dir));

            Assert.Null(error);
            Assert.Equal(200, status);
            Assert.NotNull(input);
            Assert.Equal(3, input!.Files.Count);

            var profile = ProjectProfiler.Analyze(input);

            Assert.True(profile.RequiresGpu);
            Assert.NotEmpty(profile.OptimizationFactors);
            Assert.True(Math.Abs(profile.OptimizationFactors.Sum(f => f.ImpactPercent) - 100.0) < 0.5);
            Assert.Contains(profile.OptimizationFactors, f => f.Category == "gpu_graphics");
            Assert.Contains(profile.OptimizationFactors, f => f.Category == "ai_ml");
            Assert.True(profile.ScalingExponent > 1.2);
            Assert.Equal("orbit-demo-workload", profile.SuggestedWorkload.Artifact);

            var top = profile.OptimizationFactors[0];
            Assert.Equal("gpu_graphics", top.Category);
            Assert.Contains("hero.glb", top.Evidence);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Escalate_3DShowcaseProfile_FindsBreakingPointAndCompress3DImprovesCurve()
    {
        var scanner = new ProjectSourceScanner();
        var (input, error, _) = await scanner.ScanAsync(new AnalyzeProjectRequest("preset", "3d-web-showcase"));
        Assert.Null(error);
        var profile = ProjectProfiler.Analyze(input!);
        Assert.True(profile.RequiresGpu);

        var nodes = new List<NodeCapacitySnapshot>
        {
            Snapshot("worker-a-general", 8, 16384),
            Snapshot("worker-b-gpu", 8, 16384, ("gpu.cuda", "true"), ("gpu.vram_gb", "12")),
            Snapshot("worker-c-highmem", 16, 32768),
        };

        var baseline = EscalationSimulator.Simulate(profile, nodes);
        var compressed = EscalationSimulator.Simulate(profile, nodes, optimizationSimulation: "compress-3d");

        Assert.Equal(1, baseline.EligibleNodeCount);
        Assert.Equal("worker-b-gpu", Assert.Single(baseline.EligibleNodeIds));
        Assert.Equal(6, baseline.Tiers.Count);
        Assert.NotNull(baseline.BreakingPointRps);
        Assert.True(baseline.Tiers[^1].PredictedP95Ms > baseline.Tiers[0].PredictedP95Ms);

        var baselineAt200 = baseline.Tiers.Single(t => t.TargetRps == 200);
        var compressedAt200 = compressed.Tiers.Single(t => t.TargetRps == 200);
        Assert.True(
            compressedAt200.PredictedP95Ms < baselineAt200.PredictedP95Ms ||
            (compressed.BreakingPointRps ?? int.MaxValue) > baseline.BreakingPointRps!.Value);
        Assert.Equal("compress-3d", compressed.OptimizationApplied);
    }

    private static NodeCapacitySnapshot Snapshot(string nodeId, int cores, long ramMb, params (string Key, string Value)[] capabilities) =>
        new(new WorkerNode
        {
            NodeId = nodeId,
            DisplayName = nodeId,
            Hostname = nodeId,
            Region = "lab",
            Status = NodeStatus.Online,
            TotalCpuCores = cores,
            TotalRamMb = ramMb,
            LastRttMs = 5,
            Capabilities = capabilities
                .Select(c => new NodeCapability { NodeId = nodeId, Key = c.Key, Value = c.Value })
                .ToList()
        }, 0, 0, false);
}
