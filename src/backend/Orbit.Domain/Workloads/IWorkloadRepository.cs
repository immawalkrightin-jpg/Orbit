using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orbit.Domain.Scheduling;

namespace Orbit.Domain.Workloads;

public interface IWorkloadRepository
{
    // Workloads
    Task<WorkloadSpec> CreateWorkloadAsync(WorkloadSpec spec, CancellationToken ct = default);
    Task<WorkloadSpec?> GetWorkloadAsync(string workloadId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkloadSpec>> GetAllWorkloadsAsync(CancellationToken ct = default);
    Task<bool> DeleteWorkloadAsync(string workloadId, CancellationToken ct = default);

    /// <summary>Pending/Starting/Running instance counts keyed by WorkloadId.</summary>
    Task<IReadOnlyDictionary<string, int>> GetActiveInstanceCountsAsync(CancellationToken ct = default);

    // Capacity
    /// <summary>Every registered node (with capabilities) minus its active, non-expired leases.</summary>
    Task<IReadOnlyList<NodeCapacitySnapshot>> GetNodeCapacitySnapshotsAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>
    /// Atomically re-validates the target node against all hard constraints and, if it still fits,
    /// inserts a Pending <see cref="DeploymentInstance"/> plus an active <see cref="ResourceLease"/>.
    /// Never throws for capacity conflicts; returns (false, null, reason) instead.
    /// </summary>
    Task<(bool Succeeded, DeploymentInstance? Instance, string Reason)> TryAcquireLeaseAndCreateInstanceAsync(
        WorkloadSpec spec, string targetNodeId, TimeSpan leaseTtl, CancellationToken ct = default);

    // Instances & leases
    /// <summary>Updates status; null arguments leave fields unchanged. Stopped/Failed also release the lease.</summary>
    Task<DeploymentInstance?> UpdateInstanceStatusAsync(
        string instanceId, DeploymentStatus status, string? message = null,
        string? host = null, int? port = null, int? processId = null, CancellationToken ct = default);

    Task<bool> ReleaseLeaseForInstanceAsync(string instanceId, CancellationToken ct = default);

    /// <summary>Extends every active, non-expired lease on the node to now + ttl. Returns count renewed.</summary>
    Task<int> RenewNodeLeasesAsync(string nodeId, TimeSpan ttl, CancellationToken ct = default);

    /// <summary>Deactivates active leases with ExpiresAtUtc &lt;= nowUtc and returns their instance IDs.</summary>
    Task<IReadOnlyList<string>> ExpireStaleLeasesAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    Task<IReadOnlyList<DeploymentInstance>> GetDeploymentsAsync(string? workloadId, CancellationToken ct = default);
    Task<DeploymentInstance?> GetDeploymentAsync(string instanceId, CancellationToken ct = default);

    // Decisions
    Task AddDecisionAsync(PlacementDecision decision, CancellationToken ct = default);
    Task<IReadOnlyList<PlacementDecision>> GetDecisionsForWorkloadAsync(string workloadId, int limit, CancellationToken ct = default);
}
