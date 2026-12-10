using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Domain.Nodes;
using Xunit;

namespace Orbit.UnitTests.Nodes;

public class NodeHealthEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(NodeStatus.Online, 0, NodeStatus.Online)]
    [InlineData(NodeStatus.Online, 5999, NodeStatus.Online)]
    [InlineData(NodeStatus.Online, 6000, NodeStatus.Degraded)]
    [InlineData(NodeStatus.Online, 14999, NodeStatus.Degraded)]
    [InlineData(NodeStatus.Online, 15000, NodeStatus.Offline)]
    [InlineData(NodeStatus.Degraded, 15000, NodeStatus.Offline)]
    [InlineData(NodeStatus.Degraded, 7000, NodeStatus.Degraded)]
    [InlineData(NodeStatus.Offline, 60000, NodeStatus.Offline)]
    public void Evaluate_ReturnsExpectedStatus(NodeStatus current, int elapsedMs, NodeStatus expected)
    {
        var actual = new NodeHealthEvaluator().Evaluate(
            current,
            Now - TimeSpan.FromMilliseconds(elapsedMs),
            Now,
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(15));

        Assert.Equal(expected, actual);
    }
}
