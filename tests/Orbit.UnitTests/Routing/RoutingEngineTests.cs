using System;
using System.Collections.Generic;
using System.Linq;
using Orbit.Domain.Routing;
using Xunit;

namespace Orbit.UnitTests.Routing;

public class RoutingEngineTests
{
    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan span) => Now += span;
    }

    private static RoutingCandidate Candidate(
        string instanceId,
        int active = 0,
        double? ewma = null,
        double? cpu = null,
        CircuitState state = CircuitState.Closed,
        bool probePassing = true,
        string workloadId = "w1") =>
        new(instanceId, workloadId, "node-" + instanceId, "127.0.0.1", 5000, active, ewma, cpu, state, probePassing);

    [Fact]
    public void RoundRobin_CyclesEvenlyRegardlessOfInputOrder()
    {
        var strategy = new RoundRobinRoutingStrategy();
        var a = Candidate("a");
        var b = Candidate("b");
        var c = Candidate("c");
        var orders = new List<RoutingCandidate[]>
        {
            new[] { a, b, c },
            new[] { c, a, b },
            new[] { b, c, a },
            new[] { c, b, a },
            new[] { a, c, b },
            new[] { b, a, c }
        };

        var picked = orders.Select(o => strategy.Select("w1", o)!.InstanceId).ToList();

        Assert.Equal(new[] { "a", "b", "c", "a", "b", "c" }, picked);
    }

    [Fact]
    public void RoundRobin_IsIsolatedPerWorkloadKey()
    {
        var strategy = new RoundRobinRoutingStrategy();
        var list = new[] { Candidate("a"), Candidate("b"), Candidate("c") };

        Assert.Equal("a", strategy.Select("w1", list)!.InstanceId);
        Assert.Equal("b", strategy.Select("w1", list)!.InstanceId);
        Assert.Equal("a", strategy.Select("w2", list)!.InstanceId);
        Assert.Equal("c", strategy.Select("w1", list)!.InstanceId);
        Assert.Equal("b", strategy.Select("w2", list)!.InstanceId);
    }

    [Fact]
    public void RoundRobin_ReturnsNullWhenEmpty()
    {
        Assert.Null(new RoundRobinRoutingStrategy().Select("w1", Array.Empty<RoutingCandidate>()));
    }

    [Fact]
    public void LeastConnections_PicksFewestActiveConnections()
    {
        var strategy = new LeastConnectionsRoutingStrategy();
        var list = new[] { Candidate("a", active: 4), Candidate("b", active: 1), Candidate("c", active: 3) };

        Assert.Equal("b", strategy.Select("w1", list)!.InstanceId);
    }

    [Fact]
    public void LeastConnections_TieBreaksByLowerEwmaThenInstanceId()
    {
        var strategy = new LeastConnectionsRoutingStrategy();

        var byLatency = new[]
        {
            Candidate("a", active: 2, ewma: 80),
            Candidate("b", active: 2, ewma: 20),
            Candidate("c", active: 2, ewma: 50)
        };
        Assert.Equal("b", strategy.Select("w1", byLatency)!.InstanceId);

        var byId = new[]
        {
            Candidate("z", active: 2, ewma: 20),
            Candidate("m", active: 2, ewma: 20),
            Candidate("q", active: 2, ewma: 20)
        };
        Assert.Equal("m", strategy.Select("w1", byId)!.InstanceId);

        var nullLatency = new[]
        {
            Candidate("a", active: 0, ewma: 5),
            Candidate("b", active: 0, ewma: null)
        };
        Assert.Equal("b", strategy.Select("w1", nullLatency)!.InstanceId);
    }

    [Fact]
    public void LeastConnections_ReturnsNullWhenEmpty()
    {
        Assert.Null(new LeastConnectionsRoutingStrategy().Select("w1", Array.Empty<RoutingCandidate>()));
    }

    [Fact]
    public void InfrastructureAware_PrefersFastLowCpuNodeOverSlowOrSaturated()
    {
        var strategy = new InfrastructureAwareEwmaStrategy();
        var fast = Candidate("fast", active: 0, ewma: 10, cpu: 20);
        var slow = Candidate("slow", active: 0, ewma: 400, cpu: 20);
        var saturated = Candidate("hot", active: 0, ewma: 10, cpu: 100);

        Assert.Equal("fast", strategy.Select("w1", new[] { slow, saturated, fast })!.InstanceId);
        Assert.Equal("hot", strategy.Select("w1", new[] { slow, saturated })!.InstanceId);
    }

    [Fact]
    public void InfrastructureAware_ComputesWeightedCost()
    {
        var cost = InfrastructureAwareEwmaStrategy.ComputeCost(Candidate("a", active: 2, ewma: 100, cpu: 40));

        Assert.Equal(0.50 * 20.0 + 0.30 * 40.0 + 0.20 * 40.0, cost, 6);
    }

    [Fact]
    public void InfrastructureAware_HandlesNullTelemetryDefaults()
    {
        var strategy = new InfrastructureAwareEwmaStrategy();
        var unknown = Candidate("unknown");
        var slowKnown = Candidate("known", ewma: 200, cpu: 50);

        Assert.Equal(12.5, InfrastructureAwareEwmaStrategy.ComputeCost(unknown), 6);
        Assert.Equal("unknown", strategy.Select("w1", new[] { slowKnown, unknown })!.InstanceId);
    }

    [Fact]
    public void InfrastructureAware_SaturatesAndTieBreaksByInstanceId()
    {
        var strategy = new InfrastructureAwareEwmaStrategy();
        var a = Candidate("b", active: 50, ewma: 5000, cpu: 500);
        var b = Candidate("a", active: 10, ewma: 900, cpu: 100);

        Assert.Equal(100.0, InfrastructureAwareEwmaStrategy.ComputeCost(a), 6);
        Assert.Equal(100.0, InfrastructureAwareEwmaStrategy.ComputeCost(b), 6);
        Assert.Equal("a", strategy.Select("w1", new[] { a, b })!.InstanceId);
    }

    [Fact]
    public void InfrastructureAware_ReturnsNullWhenEmpty()
    {
        Assert.Null(new InfrastructureAwareEwmaStrategy().Select("w1", Array.Empty<RoutingCandidate>()));
    }

    private static TrafficRouterSelector CreateSelector() => new(new IRoutingStrategy[]
    {
        new RoundRobinRoutingStrategy(),
        new LeastConnectionsRoutingStrategy(),
        new InfrastructureAwareEwmaStrategy()
    });

    [Fact]
    public void Selector_ResolvesStrategyNamesCaseInsensitively()
    {
        var selector = CreateSelector();
        var list = new[] { Candidate("a", active: 5), Candidate("b", active: 1) };

        var result = selector.Select("w1", "leastconnections", list);

        Assert.Equal("LeastConnections", result.StrategyName);
        Assert.Equal("b", result.Selected!.InstanceId);
        Assert.Equal("InfrastructureAware", selector.Select("w1", "INFRASTRUCTUREAWARE", list).StrategyName);
    }

    [Theory]
    [InlineData("Nonsense")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Selector_FallsBackToRoundRobin(string? name)
    {
        var selector = CreateSelector();
        var list = new[] { Candidate("a"), Candidate("b") };

        var result = selector.Select("w1", name, list);

        Assert.Equal("RoundRobin", result.StrategyName);
        Assert.Equal("a", result.Selected!.InstanceId);
    }

    [Fact]
    public void Selector_ReturnsNullSelectionOnEmptyList()
    {
        var result = CreateSelector().Select("w1", "RoundRobin", Array.Empty<RoutingCandidate>());

        Assert.Null(result.Selected);
        Assert.Equal("RoundRobin", result.StrategyName);
    }

    [Fact]
    public void Selector_ExposesAllStrategyNames()
    {
        var names = CreateSelector().StrategyNames;

        Assert.Equal(3, names.Count);
        Assert.Contains("RoundRobin", names);
        Assert.Contains("LeastConnections", names);
        Assert.Contains("InfrastructureAware", names);
    }

    private static (InstanceCircuitBreaker Breaker, FakeClock Clock) CreateBreaker()
    {
        var clock = new FakeClock();
        var breaker = new InstanceCircuitBreaker(3, TimeSpan.FromSeconds(10), () => clock.Now);
        return (breaker, clock);
    }

    [Fact]
    public void CircuitBreaker_UnknownInstanceIsClosed()
    {
        var (breaker, _) = CreateBreaker();

        Assert.Equal(CircuitState.Closed, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
    }

    [Fact]
    public void CircuitBreaker_StaysClosedAfterTwoFailuresAndOpensOnThird()
    {
        var (breaker, _) = CreateBreaker();

        breaker.RecordFailure("i1");
        breaker.RecordFailure("i1");
        Assert.Equal(CircuitState.Closed, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));

        breaker.RecordFailure("i1");
        Assert.Equal(CircuitState.Open, breaker.GetState("i1"));
        Assert.False(breaker.TryAcquirePermission("i1"));
    }

    [Fact]
    public void CircuitBreaker_SuccessResetsConsecutiveFailures()
    {
        var (breaker, _) = CreateBreaker();

        breaker.RecordFailure("i1");
        breaker.RecordFailure("i1");
        breaker.RecordSuccess("i1");
        breaker.RecordFailure("i1");
        breaker.RecordFailure("i1");

        Assert.Equal(CircuitState.Closed, breaker.GetState("i1"));
    }

    [Fact]
    public void CircuitBreaker_HalfOpenAllowsExactlyOneProbe()
    {
        var (breaker, clock) = CreateBreaker();
        for (var i = 0; i < 3; i++) breaker.RecordFailure("i1");

        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(CircuitState.Open, breaker.GetState("i1"));
        Assert.False(breaker.TryAcquirePermission("i1"));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(CircuitState.HalfOpen, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
        Assert.False(breaker.TryAcquirePermission("i1"));
        Assert.False(breaker.TryAcquirePermission("i1"));
        Assert.Equal(CircuitState.HalfOpen, breaker.GetState("i1"));
    }

    [Fact]
    public void CircuitBreaker_ProbeSuccessClosesCircuit()
    {
        var (breaker, clock) = CreateBreaker();
        for (var i = 0; i < 3; i++) breaker.RecordFailure("i1");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(breaker.TryAcquirePermission("i1"));

        breaker.RecordSuccess("i1");

        Assert.Equal(CircuitState.Closed, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
    }

    [Fact]
    public void CircuitBreaker_ProbeFailureReopensForAnotherDuration()
    {
        var (breaker, clock) = CreateBreaker();
        for (var i = 0; i < 3; i++) breaker.RecordFailure("i1");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(breaker.TryAcquirePermission("i1"));

        breaker.RecordFailure("i1");

        Assert.Equal(CircuitState.Open, breaker.GetState("i1"));
        Assert.False(breaker.TryAcquirePermission("i1"));

        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.False(breaker.TryAcquirePermission("i1"));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(CircuitState.HalfOpen, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
    }

    [Fact]
    public void CircuitBreaker_TracksInstancesIndependentlyAndRemoveResetsState()
    {
        var (breaker, _) = CreateBreaker();
        for (var i = 0; i < 3; i++) breaker.RecordFailure("i1");

        Assert.Equal(CircuitState.Open, breaker.GetState("i1"));
        Assert.Equal(CircuitState.Closed, breaker.GetState("i2"));

        breaker.Remove("i1");

        Assert.Equal(CircuitState.Closed, breaker.GetState("i1"));
        Assert.True(breaker.TryAcquirePermission("i1"));
    }

    [Fact]
    public void Metrics_BeginRequestAndDisposeTrackActiveConnections()
    {
        var tracker = new InstanceMetricsTracker();

        var first = tracker.BeginRequest("i1");
        var second = tracker.BeginRequest("i1");
        Assert.Equal(2, tracker.GetSnapshot("i1").ActiveConnections);

        first.Dispose();
        Assert.Equal(1, tracker.GetSnapshot("i1").ActiveConnections);

        first.Dispose();
        Assert.Equal(1, tracker.GetSnapshot("i1").ActiveConnections);

        second.Dispose();
        Assert.Equal(0, tracker.GetSnapshot("i1").ActiveConnections);
    }

    [Fact]
    public void Metrics_DisposeDecrementsEvenWhenRequestThrows()
    {
        var tracker = new InstanceMetricsTracker();

        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var scope = tracker.BeginRequest("i1");
            Assert.Equal(1, tracker.GetSnapshot("i1").ActiveConnections);
            throw new InvalidOperationException("boom");
        }));

        Assert.Equal(0, tracker.GetSnapshot("i1").ActiveConnections);
    }

    [Fact]
    public void Metrics_UnknownInstanceHasEmptyHealthySnapshot()
    {
        var snapshot = new InstanceMetricsTracker().GetSnapshot("nope");

        Assert.Equal(0, snapshot.ActiveConnections);
        Assert.Equal(0, snapshot.TotalRequests);
        Assert.Null(snapshot.EwmaLatencyMs);
        Assert.Null(snapshot.P50LatencyMs);
        Assert.True(snapshot.IsHealthProbePassing);
        Assert.Null(snapshot.LastProbedUtc);
    }

    [Fact]
    public void Metrics_EwmaInitializesThenAppliesAlphaPointThree()
    {
        var tracker = new InstanceMetricsTracker();

        tracker.RecordRequest("i1", 100, true);
        Assert.Equal(100.0, tracker.GetSnapshot("i1").EwmaLatencyMs!.Value, 6);

        tracker.RecordRequest("i1", 200, true);
        Assert.Equal(130.0, tracker.GetSnapshot("i1").EwmaLatencyMs!.Value, 6);

        tracker.RecordRequest("i1", 200, true);
        Assert.Equal(0.3 * 200 + 0.7 * 130.0, tracker.GetSnapshot("i1").EwmaLatencyMs!.Value, 6);
    }

    [Fact]
    public void Metrics_EwmaConvergesToSteadyLatency()
    {
        var tracker = new InstanceMetricsTracker();
        tracker.RecordRequest("i1", 500, true);

        for (var i = 0; i < 60; i++) tracker.RecordRequest("i1", 50, true);

        Assert.InRange(tracker.GetSnapshot("i1").EwmaLatencyMs!.Value, 49.99, 50.01);
    }

    [Fact]
    public void Metrics_CountsRequestsAndErrors()
    {
        var tracker = new InstanceMetricsTracker();

        tracker.RecordRequest("i1", 10, true);
        tracker.RecordRequest("i1", 10, false);
        tracker.RecordRequest("i1", 10, true);
        tracker.RecordRequest("i1", 10, false);
        tracker.RecordRequest("i2", 10, false);

        var snapshot = tracker.GetSnapshot("i1");
        Assert.Equal(4, snapshot.TotalRequests);
        Assert.Equal(2, snapshot.TotalErrors);
        Assert.Equal(1, tracker.GetSnapshot("i2").TotalRequests);
    }

    [Fact]
    public void Metrics_PercentilesMatchExpectedOverOneToHundred()
    {
        var tracker = new InstanceMetricsTracker();
        for (var i = 1; i <= 100; i++) tracker.RecordRequest("i1", i, true);

        var snapshot = tracker.GetSnapshot("i1");

        Assert.Equal(50.0, snapshot.P50LatencyMs!.Value, 6);
        Assert.Equal(95.0, snapshot.P95LatencyMs!.Value, 6);
    }

    [Fact]
    public void Metrics_PercentilesUseOnlyLastTwoHundredSamples()
    {
        var tracker = new InstanceMetricsTracker();
        for (var i = 1; i <= 300; i++) tracker.RecordRequest("i1", i, true);

        var snapshot = tracker.GetSnapshot("i1");

        Assert.Equal(300, snapshot.TotalRequests);
        Assert.Equal(200.0, snapshot.P50LatencyMs!.Value, 6);
        Assert.Equal(290.0, snapshot.P95LatencyMs!.Value, 6);
    }

    [Fact]
    public void Metrics_HealthProbeDefaultsPassingAndToggles()
    {
        var tracker = new InstanceMetricsTracker();
        var t1 = new DateTimeOffset(2026, 1, 1, 0, 0, 5, TimeSpan.Zero);
        var t2 = t1.AddSeconds(5);

        Assert.True(tracker.GetSnapshot("i1").IsHealthProbePassing);

        tracker.RecordHealthProbe("i1", false, t1);
        var failing = tracker.GetSnapshot("i1");
        Assert.False(failing.IsHealthProbePassing);
        Assert.Equal(t1, failing.LastProbedUtc);

        tracker.RecordHealthProbe("i1", true, t2);
        var passing = tracker.GetSnapshot("i1");
        Assert.True(passing.IsHealthProbePassing);
        Assert.Equal(t2, passing.LastProbedUtc);
    }

    [Fact]
    public void Metrics_RemoveDropsState()
    {
        var tracker = new InstanceMetricsTracker();
        tracker.RecordRequest("i1", 10, false);
        tracker.RecordHealthProbe("i1", false, DateTimeOffset.UtcNow);

        tracker.Remove("i1");

        var snapshot = tracker.GetSnapshot("i1");
        Assert.Equal(0, snapshot.TotalRequests);
        Assert.True(snapshot.IsHealthProbePassing);
    }
}
