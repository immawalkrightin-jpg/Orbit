namespace Orbit.Domain.Experiments;

public interface IExperimentRepository
{
    Task<ExperimentRun> CreateRunAsync(ExperimentRun run, CancellationToken ct = default);
    Task UpdateRunAsync(ExperimentRun run, CancellationToken ct = default);
    Task<ExperimentRun?> GetRunAsync(string experimentId, CancellationToken ct = default);

    /// <summary>Newest first (StartedAtUtc DESC), optionally filtered by workload.</summary>
    Task<IReadOnlyList<ExperimentRun>> GetRunsAsync(string? workloadId = null, int limit = 50, CancellationToken ct = default);

    Task<IReadOnlyList<ExperimentRun>> GetRunsByIdsAsync(IReadOnlyCollection<string> experimentIds, CancellationToken ct = default);

    /// <summary>Inserts the whole batch in a single SaveChanges / SQLite transaction. No-op when empty.</summary>
    Task AddSamplesBatchAsync(IReadOnlyCollection<ExperimentSample> samples, CancellationToken ct = default);

    /// <summary>Chronological by CapturedAtUtc, then Id.</summary>
    Task<IReadOnlyList<ExperimentSample>> GetSamplesAsync(string experimentId, CancellationToken ct = default);

    Task<bool> DeleteRunAsync(string experimentId, CancellationToken ct = default);
}
