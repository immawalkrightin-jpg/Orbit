using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orbit.Contracts.Mlops;
using Orbit.Contracts.Profiler;
using Orbit.Contracts.Workloads;
using Orbit.ControlPlane.Modules.Mlops;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Xunit;

namespace Orbit.UnitTests.Mlops;

public class PredictiveScoringAndFallbackTests
{
    // ------------------------------------------------------------------ fixtures

    private static WorkerNode MakeNode(
        string id, NodeStatus status, double cpuPercent, double rttMs, bool gpu = false) =>
        new()
        {
            NodeId = id,
            DisplayName = id,
            Hostname = $"{id}.local",
            Region = "lab",
            Status = status,
            TotalCpuCores = 8,
            TotalRamMb = 16384,
            LastSeenUtc = DateTimeOffset.UtcNow,
            LastRttMs = rttMs,
            LatestCpuPercent = cpuPercent,
            LatestUsedRamMb = 4096,
            Capabilities = gpu
                ? new List<NodeCapability>
                {
                    new() { NodeId = id, Key = "runtime.process", Value = "native", IsSimulated = false },
                    new() { NodeId = id, Key = "gpu.cuda", Value = "true", IsSimulated = true }
                }
                : new List<NodeCapability>
                {
                    new() { NodeId = id, Key = "runtime.process", Value = "native", IsSimulated = false }
                }
        };

    private static NodeCapacitySnapshot Snapshot(WorkerNode node) => new(node, 0, 0, false);

    private static WorkloadSpec MakeSpec()
    {
        var spec = new WorkloadSpec
        {
            WorkloadId = "wl-1",
            Name = "showroom",
            Artifact = "showroom",
            HealthPath = "/health",
            Replicas = 1,
            Runtime = "process",
            MinCpuCores = 1,
            MinRamMb = 256,
            ExclusiveGpu = false,
            PreferLowLoad = true,
            PreferLowRtt = true,
            SchedulingStrategy = "Predictive"
        };
        spec.SetRequiredCapabilities([]);
        return spec;
    }

    private sealed class FakePredictor(Dictionary<string, double> latencies) : IMlLatencyPredictor
    {
        public double? TryPredictLatencyMs(WorkloadSpec spec, NodeCapacitySnapshot candidate) =>
            latencies.TryGetValue(candidate.Node.NodeId, out var ms) ? ms : null;
    }

    private sealed class DelayHandler(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(delay, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"champion_model\":\"GradientBoosting\",\"predictions\":[{\"node_id\":\"worker-a\",\"predicted_latency_ms\":50.0}]}")
            };
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("Connection refused (simulated offline MLOps service).");
    }

    private static MlInferenceClient MakeClient(HttpMessageHandler handler) =>
        new(
            Options.Create(new MlopsOptions { ServiceUrl = "http://ml.invalid:8100", PredictTimeoutMs = 100 }),
            NullLogger<MlInferenceClient>.Instance,
            new HttpClient(handler));

    // ------------------------------------------------------------------ tests

    [Fact]
    public void PredictiveStrategy_UsesMlPredictions_AndRespectsHardConstraints()
    {
        var spec = MakeSpec();
        var workerA = Snapshot(MakeNode("worker-a", NodeStatus.Online, 40, 8));
        var workerB = Snapshot(MakeNode("worker-b", NodeStatus.Online, 40, 8));
        var offline = Snapshot(MakeNode("worker-offline", NodeStatus.Offline, 5, 1));
        var snapshots = new List<NodeCapacitySnapshot> { workerA, workerB, offline };

        var predictor = new FakePredictor(new Dictionary<string, double>
        {
            ["worker-a"] = 140.0,
            ["worker-b"] = 18.0,
            ["worker-offline"] = 1.0
        });
        var strategy = new PredictiveScoringStrategy(predictor);
        var scheduler = new WorkloadScheduler(new ISchedulingStrategy[] { strategy });

        var outcome = scheduler.Schedule(spec, snapshots, "Predictive");

        Assert.True(outcome.Succeeded);
        Assert.Equal("worker-b", outcome.SelectedNodeId);

        var chosen = strategy.Score(spec, workerB);
        Assert.Equal(0.0, chosen.Breakdown["fallbackToResourceAware"]);
        Assert.Equal(18.0, chosen.Breakdown["predictedLatencyMs"]);

        // The ML score alone would love the offline node (1 ms), so rejection must come from the hard filter.
        var offlineScore = strategy.Score(spec, offline);
        Assert.True(offlineScore.Score > chosen.Score);
        Assert.NotEqual("worker-offline", outcome.SelectedNodeId);
    }

    [Fact]
    public void PredictiveStrategy_FallsBackToResourceAware_WhenMlServiceTimesOutOrOffline()
    {
        var spec = MakeSpec();
        var busy = Snapshot(MakeNode("worker-a", NodeStatus.Online, 85, 30));
        var idle = Snapshot(MakeNode("worker-b", NodeStatus.Online, 10, 2));
        var snapshots = new List<NodeCapacitySnapshot> { busy, idle };

        var resourceAware = new ResourceAwareStrategy();
        var reference = new WorkloadScheduler(new ISchedulingStrategy[] { resourceAware });
        var expectedOutcome = reference.Schedule(spec, snapshots, "ResourceAware");
        var expectedScore = resourceAware.Score(spec, idle);

        var handlers = new (string Label, HttpMessageHandler Handler)[]
        {
            ("timeout", new DelayHandler(TimeSpan.FromMilliseconds(800))),
            ("offline", new ThrowingHandler())
        };

        foreach (var (label, handler) in handlers)
        {
            var client = MakeClient(handler);

            // The client itself must give up quickly (100 ms budget, 800 ms server delay) and report "no prediction".
            var stopwatch = Stopwatch.StartNew();
            var direct = client.TryPredictLatencyMs(spec, idle);
            stopwatch.Stop();
            Assert.True(direct is null, $"{label}: expected no prediction");
            Assert.True(stopwatch.ElapsedMilliseconds < 600, $"{label}: call took {stopwatch.ElapsedMilliseconds} ms");

            var strategy = new PredictiveScoringStrategy(client);
            var scored = strategy.Score(spec, idle);
            Assert.Equal(1.0, scored.Breakdown["fallbackToResourceAware"]);
            Assert.Equal(expectedScore.Score, scored.Score);

            var scheduler = new WorkloadScheduler(new ISchedulingStrategy[] { strategy });
            var outcome = scheduler.Schedule(spec, snapshots, "Predictive");

            Assert.True(outcome.Succeeded, label);
            Assert.Equal(expectedOutcome.SelectedNodeId, outcome.SelectedNodeId);
        }
    }

    [Fact]
    public void AnalyticalAdvisorFallback_ProducesProjectAndInfraOptimizations()
    {
        var suggested = new CreateWorkloadRequest(
            Name: "showroom-3d", Runtime: "process", Artifact: "orbit-demo-workload", Arguments: null,
            HealthPath: "/health", Replicas: 1, MinCpuCores: 4, MinRamMb: 8192,
            RequiredCapabilities: ["gpu.cuda"], ExclusiveGpu: true,
            PreferLowLoad: true, PreferLowRtt: true, SchedulingStrategy: "ResourceAware");
        var profile = new ComputationalProfileDto(
            ProfileId: "prof-test-3d",
            ProjectName: "Showroom 3D",
            SourceType: "preset",
            SourceTarget: "3d-web-showcase",
            FilesScanned: 42,
            TotalAssetMb: 112.0,
            DetectedStack: ["Three.js", "React"],
            RecommendedMinCpuCores: 4,
            RecommendedMinRamMb: 8192,
            RecommendedMinVramMb: 4096,
            RequiresGpu: true,
            ExclusiveGpu: true,
            RequiredCapabilities: ["gpu.cuda"],
            BaseLatencyMs: 35.0,
            CpuCostMsPerRequest: 18.0,
            PayloadKbPerRequest: 48000,
            RamPerConcurrentUserMb: 64.0,
            ScalingExponent: 1.45,
            ScalingClass: "Superlinear",
            EstimatedMaxRpsSingleNode: 95.0,
            OptimizationFactors:
            [
                new OptimizationFactorDto(
                    Factor: "Uncompressed 3D Assets",
                    Category: "gpu_graphics",
                    ImpactPercent: 61.0,
                    Severity: "Critical",
                    Evidence: "showroom_4k.glb (48 MB)",
                    RecommendedPipelineFix: "Draco + KTX2 compression",
                    EstimatedLatencyReductionPercent: 42.0)
            ],
            SuggestedWorkload: suggested);

        var nodes = new List<Orbit.Contracts.Nodes.NodeSummaryDto>
        {
            NodeMapper.ToSummary(MakeNode("worker-gpu", NodeStatus.Online, 20, 2, gpu: true)),
            NodeMapper.ToSummary(MakeNode("worker-general", NodeStatus.Online, 82, 12))
        };

        var response = AnalyticalAdvisorFallback.Build(
            "How can I reduce latency for the 3D showcase?", nodes, profile, []);

        Assert.Equal("analytical-fallback", response.Source);
        Assert.Equal("compress-3d", response.SuggestedWhatIf);
        Assert.Contains(response.ProjectOptimizations, p => p.WhatIfKey == "compress-3d");
        Assert.Equal(2, response.NodePredictions.Count);
        Assert.NotEmpty(response.InfraOptimizations);
        Assert.False(string.IsNullOrWhiteSpace(response.Answer));
    }
}
