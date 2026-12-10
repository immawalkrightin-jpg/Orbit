using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Orbit.Domain.Nodes;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;

namespace Orbit.Infrastructure.Persistence;

public sealed class WorkloadRepository(OrbitDbContext db) : IWorkloadRepository
{
    /// <summary>
    /// Process-wide gate: lease acquisition is a read-check-write sequence, so every
    /// repository instance (each with its own DbContext/connection) serializes through it.
    /// </summary>
    private static readonly SemaphoreSlim LeaseGate = new(1, 1);

    private const int MaxDecisionPage = 500;

    // ---------------- Workloads ----------------

    public async Task<WorkloadSpec> CreateWorkloadAsync(WorkloadSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(spec.WorkloadId))
            spec.WorkloadId = NewId("wl");
        if (spec.CreatedAtUtc == default)
            spec.CreatedAtUtc = DateTimeOffset.UtcNow;

        db.Workloads.Add(spec);
        await db.SaveChangesAsync(ct);
        return spec;
    }

    public Task<WorkloadSpec?> GetWorkloadAsync(string workloadId, CancellationToken ct = default) =>
        db.Workloads.AsNoTracking().FirstOrDefaultAsync(w => w.WorkloadId == workloadId, ct);

    public async Task<IReadOnlyList<WorkloadSpec>> GetAllWorkloadsAsync(CancellationToken ct = default) =>
        await db.Workloads.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct);

    public async Task<bool> DeleteWorkloadAsync(string workloadId, CancellationToken ct = default)
    {
        var spec = await db.Workloads.FirstOrDefaultAsync(w => w.WorkloadId == workloadId, ct);
        if (spec is null)
            return false;

        // Load dependents so EF cascades them even if SQLite foreign keys are disabled.
        var instances = await db.Deployments.Include(i => i.Lease).Where(i => i.WorkloadId == workloadId).ToListAsync(ct);
        var decisions = await db.PlacementDecisions.Where(d => d.WorkloadId == workloadId).ToListAsync(ct);

        db.Deployments.RemoveRange(instances);
        db.PlacementDecisions.RemoveRange(decisions);
        db.Workloads.Remove(spec);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyDictionary<string, int>> GetActiveInstanceCountsAsync(CancellationToken ct = default)
    {
        var rows = await db.Deployments.AsNoTracking()
            .Where(i => i.Status == DeploymentStatus.Pending
                     || i.Status == DeploymentStatus.Starting
                     || i.Status == DeploymentStatus.Running)
            .GroupBy(i => i.WorkloadId)
            .Select(g => new { WorkloadId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.WorkloadId, r => r.Count);
    }

    // ---------------- Capacity ----------------

    public async Task<IReadOnlyList<NodeCapacitySnapshot>> GetNodeCapacitySnapshotsAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var nodes = await db.Nodes.AsNoTracking()
            .Include(n => n.Capabilities)
            .OrderBy(n => n.NodeId)
            .ToListAsync(ct);

        var leasesByNode = (await ActiveLeases(nowUtc).AsNoTracking().ToListAsync(ct))
            .ToLookup(l => l.NodeId);

        return nodes.Select(n => BuildSnapshot(n, leasesByNode[n.NodeId])).ToList();
    }

    public async Task<(bool Succeeded, DeploymentInstance? Instance, string Reason)> TryAcquireLeaseAndCreateInstanceAsync(
        WorkloadSpec spec, string targetNodeId, TimeSpan leaseTtl, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetNodeId);
        if (leaseTtl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseTtl), "Lease TTL must be positive.");

        await LeaseGate.WaitAsync(ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var now = DateTimeOffset.UtcNow;

                if (!await db.Workloads.AnyAsync(w => w.WorkloadId == spec.WorkloadId, ct))
                    return await RejectAsync(tx, $"Workload '{spec.WorkloadId}' does not exist");

                var node = await db.Nodes.AsNoTracking()
                    .Include(n => n.Capabilities)
                    .FirstOrDefaultAsync(n => n.NodeId == targetNodeId, ct);
                if (node is null)
                    return await RejectAsync(tx, $"Node '{targetNodeId}' is not registered");

                // Re-check every hard constraint (Online, runtime, capabilities, GPU, CPU, RAM)
                // against the lease table as it is *now*, inside the lock + transaction.
                var nodeLeases = await ActiveLeases(now).AsNoTracking()
                    .Where(l => l.NodeId == targetNodeId)
                    .ToListAsync(ct);
                var reasons = HardConstraintFilter.Evaluate(spec, BuildSnapshot(node, nodeLeases));
                if (reasons.Count > 0)
                    return await RejectAsync(tx, string.Join("; ", reasons));

                var instanceId = NewId("inst");
                var instance = new DeploymentInstance
                {
                    InstanceId = instanceId,
                    WorkloadId = spec.WorkloadId,
                    NodeId = targetNodeId,
                    Status = DeploymentStatus.Pending,
                    Message = "Lease acquired; awaiting deployment",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    Lease = new ResourceLease
                    {
                        LeaseId = NewId("lease"),
                        InstanceId = instanceId,
                        NodeId = targetNodeId,
                        ReservedCpuCores = spec.MinCpuCores,
                        ReservedRamMb = spec.MinRamMb,
                        ExclusiveGpu = spec.ExclusiveGpu,
                        ExpiresAtUtc = now + leaseTtl,
                        IsActive = true,
                    },
                };

                db.Deployments.Add(instance);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return (true, instance, "Lease acquired");
            }
            catch (DbUpdateException ex)
            {
                db.ChangeTracker.Clear();
                await tx.RollbackAsync(CancellationToken.None);
                return (false, null, $"Lease could not be persisted: {ex.GetBaseException().Message}");
            }
        }
        finally
        {
            LeaseGate.Release();
        }
    }

    // ---------------- Instances & leases ----------------

    public async Task<DeploymentInstance?> UpdateInstanceStatusAsync(
        string instanceId, DeploymentStatus status, string? message = null,
        string? host = null, int? port = null, int? processId = null, CancellationToken ct = default)
    {
        var instance = await db.Deployments.Include(i => i.Lease).FirstOrDefaultAsync(i => i.InstanceId == instanceId, ct);
        if (instance is null)
            return null;

        instance.Status = status;
        if (message is not null) instance.Message = message;
        if (host is not null) instance.Host = host;
        if (port is not null) instance.Port = port;
        if (processId is not null) instance.ProcessId = processId;
        instance.UpdatedAtUtc = DateTimeOffset.UtcNow;

        // Terminal states free their reservation.
        if (status is DeploymentStatus.Stopped or DeploymentStatus.Failed && instance.Lease is { IsActive: true } lease)
            lease.IsActive = false;

        await db.SaveChangesAsync(ct);
        return instance;
    }

    public async Task<bool> ReleaseLeaseForInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        var lease = await db.Leases.FirstOrDefaultAsync(l => l.InstanceId == instanceId && l.IsActive, ct);
        if (lease is null)
            return false;

        lease.IsActive = false;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> RenewNodeLeasesAsync(string nodeId, TimeSpan ttl, CancellationToken ct = default)
    {
        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), "Lease TTL must be positive.");

        var now = DateTimeOffset.UtcNow;
        var leases = await ActiveLeases(now).Where(l => l.NodeId == nodeId).ToListAsync(ct);
        if (leases.Count == 0)
            return 0;

        foreach (var lease in leases)
            lease.ExpiresAtUtc = now + ttl;

        await db.SaveChangesAsync(ct);
        return leases.Count;
    }

    public async Task<IReadOnlyList<string>> ExpireStaleLeasesAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var stale = await db.Leases
            .Where(l => l.IsActive && l.ExpiresAtUtc <= nowUtc)
            .ToListAsync(ct);
        if (stale.Count == 0)
            return Array.Empty<string>();

        foreach (var lease in stale)
            lease.IsActive = false;

        await db.SaveChangesAsync(ct);
        return stale.Select(l => l.InstanceId).ToList();
    }

    public async Task<IReadOnlyList<DeploymentInstance>> GetDeploymentsAsync(string? workloadId, CancellationToken ct = default)
    {
        var query = db.Deployments.AsNoTracking().Include(i => i.Lease).AsQueryable();
        if (!string.IsNullOrWhiteSpace(workloadId))
            query = query.Where(i => i.WorkloadId == workloadId);

        return await query
            .OrderByDescending(i => i.CreatedAtUtc)
            .ThenBy(i => i.InstanceId)
            .ToListAsync(ct);
    }

    public Task<DeploymentInstance?> GetDeploymentAsync(string instanceId, CancellationToken ct = default) =>
        db.Deployments.AsNoTracking().Include(i => i.Lease).FirstOrDefaultAsync(i => i.InstanceId == instanceId, ct);

    // ---------------- Decisions ----------------

    public async Task AddDecisionAsync(PlacementDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.DecidedAtUtc == default)
            decision.DecidedAtUtc = DateTimeOffset.UtcNow;

        db.PlacementDecisions.Add(decision);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PlacementDecision>> GetDecisionsForWorkloadAsync(string workloadId, int limit, CancellationToken ct = default) =>
        await db.PlacementDecisions.AsNoTracking()
            .Where(d => d.WorkloadId == workloadId)
            .OrderByDescending(d => d.DecidedAtUtc)
            .ThenBy(d => d.DecisionId)
            .Take(Math.Clamp(limit, 1, MaxDecisionPage))
            .ToListAsync(ct);

    // ---------------- Helpers ----------------

    private IQueryable<ResourceLease> ActiveLeases(DateTimeOffset nowUtc) =>
        db.Leases.Where(l => l.IsActive && l.ExpiresAtUtc > nowUtc);

    private static NodeCapacitySnapshot BuildSnapshot(WorkerNode node, IEnumerable<ResourceLease> activeLeases)
    {
        int cpu = 0;
        long ram = 0;
        bool gpu = false;
        foreach (var lease in activeLeases)
        {
            cpu += lease.ReservedCpuCores;
            ram += lease.ReservedRamMb;
            gpu |= lease.ExclusiveGpu;
        }
        return new NodeCapacitySnapshot(node, cpu, ram, gpu);
    }

    private static async Task<(bool Succeeded, DeploymentInstance? Instance, string Reason)> RejectAsync(
        IDbContextTransaction tx, string reason)
    {
        await tx.RollbackAsync(CancellationToken.None);
        return (false, null, reason);
    }

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
