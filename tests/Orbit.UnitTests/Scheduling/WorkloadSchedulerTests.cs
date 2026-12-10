using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Xunit;

namespace Orbit.UnitTests.Scheduling;

public class WorkloadSchedulerTests
{
    private static readonly WorkloadScheduler Scheduler =
        new(new ISchedulingStrategy[] { new FirstFitStrategy(), new ResourceAwareStrategy() });

    // ---------------- Hard constraints ----------------

    [Theory]
    [InlineData(NodeStatus.Offline)]
    [InlineData(NodeStatus.Degraded)]
    public void NonOnlineNode_IsRejected(NodeStatus status)
    {
        var reasons = HardConstraintFilter.Evaluate(Spec(), Snap(Node("node-a", status)));

        Assert.Equal(new[] { $"Node is {status} (must be Online)" }, reasons);
    }

    [Fact]
    public void MissingRuntimeCapability_IsRejected()
    {
        var reasons = HardConstraintFilter.Evaluate(Spec(runtime: "docker"), Snap(Node("node-a")));

        Assert.Equal(new[] { "Missing runtime capability 'runtime.docker'" }, reasons);
    }

    [Fact]
    public void RequiredCapabilities_MatchCaseInsensitively_AndReportOnlyMissingOnes()
    {
        var node = Node("node-a", caps: new[] { "runtime.process", "arch.x64" });

        var reasons = HardConstraintFilter.Evaluate(Spec(required: new[] { "ARCH.X64", "region.eu" }), Snap(node));

        Assert.Equal(new[] { "Missing required capability 'region.eu'" }, reasons);
    }

    [Fact]
    public void ExclusiveGpu_WithoutCuda_IsRejected()
    {
        var reasons = HardConstraintFilter.Evaluate(Spec(gpu: true), Snap(Node("node-a")));

        Assert.Equal(new[] { "Missing required capability 'gpu.cuda' for exclusive GPU" }, reasons);
    }

    [Fact]
    public void ExclusiveGpu_AlreadyLeased_IsRejected()
    {
        var node = Node("node-gpu", caps: new[] { "runtime.process", "gpu.cuda" });

        var reasons = HardConstraintFilter.Evaluate(Spec(gpu: true), Snap(node, gpuLeased: true));

        Assert.Equal(new[] { "Exclusive GPU is already leased" }, reasons);
    }

    [Fact]
    public void InsufficientCpuAndRam_AfterReservations_BothRejected()
    {
        var node = Node("node-a", cores: 4, ramMb: 8192);

        var reasons = HardConstraintFilter.Evaluate(
            Spec(cpu: 2, ramMb: 512),
            Snap(node, reservedCpu: 3, reservedRamMb: 7936));

        Assert.Equal(new[]
        {
            "Insufficient free CPU cores (need 2, available 1)",
            "Insufficient free RAM (need 512 MB, available 256 MB)",
        }, reasons);
    }

    [Fact]
    public void Filter_NeverShortCircuits_CollectsEveryViolation()
    {
        var node = Node("node-x", NodeStatus.Offline, cores: 1, ramMb: 128, caps: Array.Empty<string>());

        var reasons = HardConstraintFilter.Evaluate(
            Spec(cpu: 2, ramMb: 256, gpu: true, required: new[] { "fpga" }),
            Snap(node));

        Assert.Equal(new[]
        {
            "Node is Offline (must be Online)",
            "Missing runtime capability 'runtime.process'",
            "Missing required capability 'fpga'",
            "Missing required capability 'gpu.cuda' for exclusive GPU",
            "Insufficient free CPU cores (need 2, available 1)",
            "Insufficient free RAM (need 256 MB, available 128 MB)",
        }, reasons);
    }

    // ---------------- Strategies ----------------

    [Fact]
    public void FirstFit_PicksAlphabeticallyFirstEligible_ResourceAware_PicksBestHeadroom()
    {
        var candidates = MixedCluster();

        var firstFit = Scheduler.Schedule(Spec(), candidates, "FirstFit");
        var resourceAware = Scheduler.Schedule(Spec(), candidates, "ResourceAware");

        // FirstFit: node-a is offline, so node-b is the first eligible by NodeId.
        Assert.True(firstFit.Succeeded);
        Assert.Equal("FirstFit", firstFit.StrategyName);
        Assert.Equal("node-b", firstFit.SelectedNodeId);
        Assert.Equal(new[] { "node-a", "node-b", "node-c" }, firstFit.Evaluations.Select(e => e.NodeId));
        Assert.Equal(100.0, firstFit.Evaluations.Single(e => e.NodeId == "node-b").ScoreBreakdown["firstFit"]);

        // ResourceAware: node-c is idle, unreserved and close.
        Assert.True(resourceAware.Succeeded);
        Assert.Equal("ResourceAware", resourceAware.StrategyName);
        Assert.Equal("node-c", resourceAware.SelectedNodeId);

        var offline = resourceAware.Evaluations.Single(e => e.NodeId == "node-a");
        Assert.False(offline.Eligible);
        Assert.Null(offline.Score);
        Assert.Contains("Node is Offline (must be Online)", offline.RejectionReasons);

        var best = resourceAware.Evaluations.Single(e => e.NodeId == "node-c");
        Assert.Equal(new[] { "cpuHeadroom", "lowLoad", "lowRtt", "ramHeadroom" }, best.ScoreBreakdown.Keys.OrderBy(k => k));
        Assert.Equal(100.0, best.ScoreBreakdown["cpuHeadroom"]);
        Assert.Equal(100.0, best.ScoreBreakdown["ramHeadroom"]);
        Assert.Equal(90.0, best.ScoreBreakdown["lowLoad"]);
        Assert.Equal(83.33, best.ScoreBreakdown["lowRtt"]);
        Assert.Equal(95.0, best.Score!.Value, 2);

        var busy = resourceAware.Evaluations.Single(e => e.NodeId == "node-b");
        Assert.Equal(19.17, busy.Score!.Value, 2);
        Assert.Contains("node-c", resourceAware.Summary);
    }

    [Fact]
    public void ResourceAware_WithPreferencesOff_UsesOnlyHeadroomWeights()
    {
        var spec = Spec();
        spec.PreferLowLoad = false;
        spec.PreferLowRtt = false;
        var node = Node("node-b", cores: 8, ramMb: 16384, cpuPercent: 90, rttMs: 200);

        var (score, breakdown) = new ResourceAwareStrategy().Score(spec, Snap(node, reservedCpu: 6, reservedRamMb: 12288));

        Assert.Equal(new[] { "cpuHeadroom", "ramHeadroom" }, breakdown.Keys.OrderBy(k => k));
        Assert.Equal(25.0, score, 2);
    }

    [Fact]
    public void EqualScores_TieBreakByNodeIdAscending_RegardlessOfInputOrder()
    {
        var outcome = Scheduler.Schedule(Spec(), new[] { Snap(Node("node-z")), Snap(Node("node-m")) });

        Assert.Equal("node-m", outcome.SelectedNodeId);
        Assert.Equal(new[] { "node-m", "node-z" }, outcome.Evaluations.Select(e => e.NodeId));
    }

    [Fact]
    public void NoEligibleNodes_FailsWithAllRejectionTracesIntact()
    {
        var candidates = new[]
        {
            Snap(Node("node-a", NodeStatus.Offline)),
            Snap(Node("node-b", cores: 1)),
            Snap(Node("node-c", caps: new[] { "runtime.docker" })),
        };

        var outcome = Scheduler.Schedule(Spec(cpu: 2), candidates, "ResourceAware");

        Assert.False(outcome.Succeeded);
        Assert.Null(outcome.SelectedNodeId);
        Assert.Equal(3, outcome.Evaluations.Count);
        Assert.All(outcome.Evaluations, e =>
        {
            Assert.False(e.Eligible);
            Assert.Null(e.Score);
            Assert.NotEmpty(e.RejectionReasons);
        });
        Assert.Contains("Node is Offline (must be Online)", outcome.Evaluations[0].RejectionReasons);
        Assert.Contains("Insufficient free CPU cores (need 2, available 1)", outcome.Evaluations[1].RejectionReasons);
        Assert.Contains("Missing runtime capability 'runtime.process'", outcome.Evaluations[2].RejectionReasons);
        Assert.Contains("No eligible node", outcome.Summary);
    }

    [Fact]
    public void StrategyResolution_IsCaseInsensitive_AndFallsBackToResourceAware()
    {
        var candidates = new[] { Snap(Node("node-a")) };

        Assert.Equal("FirstFit", Scheduler.Schedule(Spec(), candidates, "firstfit").StrategyName);

        var spec = Spec();
        spec.SchedulingStrategy = "Quantum";
        var fallback = Scheduler.Schedule(spec, candidates);
        Assert.Equal("ResourceAware", fallback.StrategyName);
        Assert.Contains("Unknown strategy 'Quantum'", fallback.Summary);
    }

    // ---------------- Helpers ----------------

    private static NodeCapacitySnapshot[] MixedCluster() => new[]
    {
        // Deliberately unsorted input.
        Snap(Node("node-c", cpuPercent: 10, rttMs: 5)),
        Snap(Node("node-a", NodeStatus.Offline, cpuPercent: 0, rttMs: 1)),
        Snap(Node("node-b", cpuPercent: 90, rttMs: 200), reservedCpu: 6, reservedRamMb: 12288),
    };

    private static WorkerNode Node(
        string id,
        NodeStatus status = NodeStatus.Online,
        int cores = 8,
        long ramMb = 16384,
        double? cpuPercent = 20,
        double? rttMs = 10,
        string[]? caps = null)
    {
        var now = DateTimeOffset.UtcNow;
        var node = new WorkerNode
        {
            NodeId = id,
            DisplayName = id,
            Hostname = id,
            Region = "test",
            TotalCpuCores = cores,
            TotalRamMb = ramMb,
            Status = status,
            LastSeenUtc = now,
            LastRttMs = rttMs,
            LatestCpuPercent = cpuPercent,
            RegisteredAtUtc = now,
        };
        foreach (var key in caps ?? new[] { "runtime.process" })
            node.Capabilities.Add(new NodeCapability { NodeId = id, Key = key, Value = "true" });
        return node;
    }

    private static NodeCapacitySnapshot Snap(WorkerNode node, int reservedCpu = 0, long reservedRamMb = 0, bool gpuLeased = false) =>
        new(node, reservedCpu, reservedRamMb, gpuLeased);

    private static WorkloadSpec Spec(
        int cpu = 1,
        long ramMb = 256,
        bool gpu = false,
        string runtime = "process",
        string[]? required = null)
    {
        var spec = new WorkloadSpec
        {
            WorkloadId = "wl-test",
            Name = "test-workload",
            Artifact = "workloads/test",
            Runtime = runtime,
            MinCpuCores = cpu,
            MinRamMb = ramMb,
            ExclusiveGpu = gpu,
        };
        spec.SetRequiredCapabilities(required ?? Array.Empty<string>());
        return spec;
    }
}
