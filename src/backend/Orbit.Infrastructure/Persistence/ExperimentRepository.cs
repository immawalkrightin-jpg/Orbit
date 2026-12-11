using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Experiments;

namespace Orbit.Infrastructure.Persistence;

public class ExperimentRepository(OrbitDbContext db) : IExperimentRepository
{
    public async Task<ExperimentRun> CreateRunAsync(ExperimentRun run, CancellationToken ct = default)
    {
        db.Experiments.Add(run);
        await db.SaveChangesAsync(ct);
        return run;
    }

    public async Task UpdateRunAsync(ExperimentRun run, CancellationToken ct = default)
    {
        var tracked = db.Experiments.Local.FirstOrDefault(x => x.ExperimentId == run.ExperimentId);
        if (tracked is null)
            db.Experiments.Update(run);
        else if (!ReferenceEquals(tracked, run))
            db.Entry(tracked).CurrentValues.SetValues(run);

        await db.SaveChangesAsync(ct);
    }

    public Task<ExperimentRun?> GetRunAsync(string experimentId, CancellationToken ct = default) =>
        db.Experiments.AsNoTracking().FirstOrDefaultAsync(x => x.ExperimentId == experimentId, ct);

    public async Task<IReadOnlyList<ExperimentRun>> GetRunsAsync(string? workloadId = null, int limit = 50, CancellationToken ct = default)
    {
        var query = db.Experiments.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(workloadId))
            query = query.Where(x => x.WorkloadId == workloadId);

        return await query
            .OrderByDescending(x => x.StartedAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ExperimentRun>> GetRunsByIdsAsync(IReadOnlyCollection<string> experimentIds, CancellationToken ct = default)
    {
        if (experimentIds.Count == 0) return [];
        var ids = experimentIds.Distinct().ToList();

        return await db.Experiments.AsNoTracking()
            .Where(x => ids.Contains(x.ExperimentId))
            .OrderByDescending(x => x.StartedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddSamplesBatchAsync(IReadOnlyCollection<ExperimentSample> samples, CancellationToken ct = default)
    {
        if (samples.Count == 0) return;

        db.ExperimentSamples.AddRange(samples);
        try
        {
            // One SaveChangesAsync => one SQLite transaction => minimal write-lock time.
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            // Don't let tens of thousands of samples pile up in the change tracker.
            foreach (var s in samples)
                db.Entry(s).State = EntityState.Detached;
        }
    }

    public async Task<IReadOnlyList<ExperimentSample>> GetSamplesAsync(string experimentId, CancellationToken ct = default) =>
        await db.ExperimentSamples.AsNoTracking()
            .Where(x => x.ExperimentId == experimentId)
            .OrderBy(x => x.CapturedAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

    public async Task<bool> DeleteRunAsync(string experimentId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.ExperimentSamples.Where(x => x.ExperimentId == experimentId).ExecuteDeleteAsync(ct);
        var deleted = await db.Experiments.Where(x => x.ExperimentId == experimentId).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);

        foreach (var e in db.ChangeTracker.Entries<ExperimentRun>().Where(e => e.Entity.ExperimentId == experimentId).ToList())
            e.State = EntityState.Detached;

        return deleted > 0;
    }
}
