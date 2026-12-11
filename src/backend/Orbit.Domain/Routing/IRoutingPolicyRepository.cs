using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit.Domain.Routing;

public interface IRoutingPolicyRepository
{
    Task<WorkloadRoutingPolicy?> GetPolicyAsync(string workloadId, CancellationToken ct = default);

    Task<IReadOnlyList<WorkloadRoutingPolicy>> GetAllPoliciesAsync(CancellationToken ct = default);

    Task<WorkloadRoutingPolicy> UpsertPolicyAsync(string workloadId, string strategy, CancellationToken ct = default);
}
