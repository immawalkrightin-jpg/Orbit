namespace Orbit.Domain.Nodes;

public interface INodeRepository
{
    Task UpsertNodeAsync(WorkerNode node, IReadOnlyCollection<NodeCapability> capabilities, CancellationToken ct);
    Task RecordTelemetryAsync(NodeTelemetrySnapshot snapshot, int maxRetainedPerNode = 500, CancellationToken ct = default);
    Task UpdateNodeHealthAsync(string nodeId, NodeStatus status, DateTimeOffset lastSeenUtc, double? lastRttMs, CancellationToken ct);
    Task AddEventAsync(NodeEvent nodeEvent, CancellationToken ct);

    /// <summary>Replaces a node's capabilities. Returns the updated node, or null when the node does not exist.</summary>
    Task<WorkerNode?> UpdateCapabilitiesAsync(string nodeId, IReadOnlyCollection<NodeCapability> capabilities, CancellationToken ct) =>
        Task.FromResult<WorkerNode?>(null);

    Task<List<WorkerNode>> GetAllNodesAsync(CancellationToken ct);
    Task<(WorkerNode Node, NodeTelemetrySnapshot? Latest)?> GetNodeWithLatestTelemetryAsync(string nodeId, CancellationToken ct);
    Task<bool> NodeExistsAsync(string nodeId, CancellationToken ct);
    Task<List<NodeTelemetrySnapshot>> GetTelemetryAsync(string nodeId, int limit, CancellationToken ct);
    Task<List<NodeEvent>> GetRecentEventsAsync(int limit, CancellationToken ct);
}
