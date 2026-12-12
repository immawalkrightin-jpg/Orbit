using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orbit.Domain.Scheduling;

namespace Orbit.Domain.Workloads;

public interface IWorkloadRepository
{
    Task<WorkloadSpec> CreateWorkloadAsync(WorkloadSpec spec, CancellationToken ct = default);
    Task<WorkloadSpec?> GetWorkloadAsync(string workloadId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkloadSpec>> GetAllWorkloadsAsync(CancellationToken ct = default);
    Task<bool> DeleteWorkloadAsync(string workloadId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, int>> GetActiveInstanceCountsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<NodeCapacitySnapshot>> GetNodeCapacitySnapshotsAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    Task<(bool Succeeded, DeploymentInstance? Instance, string Reason)> TryAcquireLeaseAndCreateInstanceAsync(
        WorkloadSpec spec, string targetNodeId, TimeSpan leaseTtl, CancellationToken ct = default);

    Task<DeploymentInstance?> UpdateInstanceStatusAsync(
        string instanceId, DeploymentStatus status, string? message = null,
        string? host = null, int? port = null, int? processId = null, CancellationToken ct = default);

    Task<bool> ReleaseLeaseForInstanceAsync(string instanceId, CancellationToken ct = default);

    Task<int> RenewNodeLeasesAsync(string nodeId, TimeSpan ttl, CancellationToken ct = default);

    Task<IReadOnlyList<string>> ExpireStaleLeasesAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    Task<IReadOnlyList<DeploymentInstance>> GetDeploymentsAsync(string? workloadId, CancellationToken ct = default);
    Task<DeploymentInstance?> GetDeploymentAsync(string instanceId, CancellationToken ct = default);

    Task AddDecisionAsync(PlacementDecision decision, CancellationToken ct = default);
    Task<IReadOnlyList<PlacementDecision>> GetDecisionsForWorkloadAsync(string workloadId, int limit, CancellationToken ct = default);
}
