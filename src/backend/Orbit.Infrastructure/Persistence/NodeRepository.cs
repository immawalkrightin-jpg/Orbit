using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Nodes;

namespace Orbit.Infrastructure.Persistence;

public class NodeRepository(OrbitDbContext db) : INodeRepository
{
    public async Task UpsertNodeAsync(WorkerNode node, IReadOnlyCollection<NodeCapability> capabilities, CancellationToken ct)
    {
        // Copy first, so the caller's objects are never tracked or mutated.
        var caps = capabilities
            .Select(c => new NodeCapability { NodeId = node.NodeId, Key = c.Key, Value = c.Value, IsSimulated = c.IsSimulated })
            .ToList();

        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var existing = await db.Nodes.SingleOrDefaultAsync(n => n.NodeId == node.NodeId, ct);
        var target = existing ?? new WorkerNode { NodeId = node.NodeId };
        var registeredAt = existing?.RegisteredAtUtc ?? node.RegisteredAtUtc;
        if (existing is null) db.Nodes.Add(target);
        db.Entry(target).CurrentValues.SetValues(node);
        target.RegisteredAtUtc = registeredAt;

        await db.Capabilities.Where(c => c.NodeId == node.NodeId).ExecuteDeleteAsync(ct);
        db.Capabilities.AddRange(caps);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    public async Task<WorkerNode?> UpdateCapabilitiesAsync(string nodeId, IReadOnlyCollection<NodeCapability> capabilities, CancellationToken ct)
    {
        // Deduplicate by trimmed key (case-insensitive, last wins) into fresh rows, so the caller's objects are never tracked.
        var byKey = new Dictionary<string, NodeCapability>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in capabilities)
        {
            var key = c.Key?.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            byKey[key] = new NodeCapability { NodeId = nodeId, Key = key, Value = c.Value, IsSimulated = c.IsSimulated };
        }
        var caps = byKey.Values.ToList();

        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (!await db.Nodes.AnyAsync(n => n.NodeId == nodeId, ct)) return null;

        await db.Capabilities.Where(c => c.NodeId == nodeId).ExecuteDeleteAsync(ct);
        db.Capabilities.AddRange(caps);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();

        return await db.Nodes.AsNoTracking().Include(n => n.Capabilities)
            .SingleOrDefaultAsync(n => n.NodeId == nodeId, ct);
    }

    public async Task RecordTelemetryAsync(NodeTelemetrySnapshot snapshot, int maxRetainedPerNode = 500, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.Telemetry.Add(snapshot);
        await db.SaveChangesAsync(ct);

        await db.Nodes.Where(n => n.NodeId == snapshot.NodeId).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.LatestCpuPercent, snapshot.CpuUsagePercent)
            .SetProperty(n => n.LatestUsedRamMb, snapshot.UsedRamMb)
            .SetProperty(n => n.LastSeenUtc, snapshot.CapturedAtUtc.ToUniversalTime()), ct);

        var staleIds = await db.Telemetry
            .Where(t => t.NodeId == snapshot.NodeId)
            .OrderByDescending(t => t.CapturedAtUtc).ThenByDescending(t => t.Id)
            .Skip(maxRetainedPerNode)
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (staleIds.Count > 0)
            await db.Telemetry.Where(t => staleIds.Contains(t.Id)).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);
    }

    // A null RTT keeps the last measured value.
    public Task UpdateNodeHealthAsync(string nodeId, NodeStatus status, DateTimeOffset lastSeenUtc, double? lastRttMs, CancellationToken ct) =>
        db.Nodes.Where(n => n.NodeId == nodeId).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.Status, status)
            .SetProperty(n => n.LastSeenUtc, lastSeenUtc.ToUniversalTime())
            .SetProperty(n => n.LastRttMs, n => lastRttMs ?? n.LastRttMs), ct);

    public async Task AddEventAsync(NodeEvent nodeEvent, CancellationToken ct)
    {
        db.Events.Add(nodeEvent);
        await db.SaveChangesAsync(ct);
    }

    public Task<List<WorkerNode>> GetAllNodesAsync(CancellationToken ct) =>
        db.Nodes.AsNoTracking().Include(n => n.Capabilities).OrderBy(n => n.NodeId).ToListAsync(ct);

    public async Task<(WorkerNode Node, NodeTelemetrySnapshot? Latest)?> GetNodeWithLatestTelemetryAsync(string nodeId, CancellationToken ct)
    {
        var node = await db.Nodes.AsNoTracking().Include(n => n.Capabilities)
            .SingleOrDefaultAsync(n => n.NodeId == nodeId, ct);
        if (node is null) return null;
        var latest = (await GetTelemetryAsync(nodeId, 1, ct)).FirstOrDefault();
        return (node, latest);
    }

    public Task<bool> NodeExistsAsync(string nodeId, CancellationToken ct) =>
        db.Nodes.AnyAsync(n => n.NodeId == nodeId, ct);

    public async Task<List<NodeTelemetrySnapshot>> GetTelemetryAsync(string nodeId, int limit, CancellationToken ct)
    {
        var rows = await db.Telemetry.AsNoTracking()
            .Where(t => t.NodeId == nodeId)
            .OrderByDescending(t => t.CapturedAtUtc).ThenByDescending(t => t.Id)
            .Take(limit)
            .ToListAsync(ct);
        rows.Reverse();
        return rows;
    }

    public Task<List<NodeEvent>> GetRecentEventsAsync(int limit, CancellationToken ct) =>
        db.Events.AsNoTracking()
            .OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.Id)
            .Take(limit)
            .ToListAsync(ct);
}
