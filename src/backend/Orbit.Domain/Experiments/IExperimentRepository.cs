namespace Orbit.Domain.Experiments;

public interface IExperimentRepository
{
    Task<ExperimentRun> CreateRunAsync(ExperimentRun run, CancellationToken ct = default);
    Task UpdateRunAsync(ExperimentRun run, CancellationToken ct = default);
    Task<ExperimentRun?> GetRunAsync(string experimentId, CancellationToken ct = default);

    Task<IReadOnlyList<ExperimentRun>> GetRunsAsync(string? workloadId = null, int limit = 50, CancellationToken ct = default);

    Task<IReadOnlyList<ExperimentRun>> GetRunsByIdsAsync(IReadOnlyCollection<string> experimentIds, CancellationToken ct = default);

    Task AddSamplesBatchAsync(IReadOnlyCollection<ExperimentSample> samples, CancellationToken ct = default);

    Task<IReadOnlyList<ExperimentSample>> GetSamplesAsync(string experimentId, CancellationToken ct = default);

    Task<bool> DeleteRunAsync(string experimentId, CancellationToken ct = default);
}
