using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Routing;

namespace Orbit.Infrastructure.Persistence;

public class RoutingPolicyRepository(OrbitDbContext db) : IRoutingPolicyRepository
{
    public Task<WorkloadRoutingPolicy?> GetPolicyAsync(string workloadId, CancellationToken ct = default) =>
        db.RoutingPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.WorkloadId == workloadId, ct);

    public async Task<IReadOnlyList<WorkloadRoutingPolicy>> GetAllPoliciesAsync(CancellationToken ct = default) =>
        await db.RoutingPolicies.AsNoTracking().OrderBy(p => p.WorkloadId).ToListAsync(ct);

    public async Task<WorkloadRoutingPolicy> UpsertPolicyAsync(string workloadId, string strategy, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var existing = await db.RoutingPolicies.FirstOrDefaultAsync(p => p.WorkloadId == workloadId, ct);

        if (existing is null)
        {
            existing = new WorkloadRoutingPolicy { WorkloadId = workloadId, Strategy = strategy, UpdatedAtUtc = now };
            db.RoutingPolicies.Add(existing);
        }
        else
        {
            existing.Strategy = strategy;
            existing.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(ct);
        return existing;
    }
}
