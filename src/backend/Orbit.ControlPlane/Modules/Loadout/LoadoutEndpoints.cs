using Orbit.Contracts.Loadout;
using Orbit.Domain.Experiments;

namespace Orbit.ControlPlane.Modules.Loadout;

public static class LoadoutEndpoints
{
    public static void MapLoadoutEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/loadout");

        api.MapPost("/experiments", async (
            StartExperimentRequest req, LoadoutRunnerService runner, HttpContext ctx, CancellationToken ct) =>
        {
            var port = ctx.Connection.LocalPort;
            var baseUrl = port > 0 ? $"http://127.0.0.1:{port}" : "http://127.0.0.1:5080";

            var (run, error, status) = await runner.StartAsync(req, baseUrl, ct);
            return run is null
                ? Results.Json(new { error }, statusCode: status)
                : Results.Json(run, statusCode: StatusCodes.Status202Accepted);
        });

        api.MapGet("/experiments", async (
            IExperimentRepository repo, CancellationToken ct, string? workloadId = null, int limit = 50) =>
        {
            var runs = await repo.GetRunsAsync(workloadId, Math.Clamp(limit, 1, 200), ct);
            return Results.Ok(runs.Select(LoadoutMapper.ToDto).ToList());
        });

        api.MapGet("/experiments/{experimentId}", async (
            string experimentId, IExperimentRepository repo, CancellationToken ct) =>
        {
            var run = await repo.GetRunAsync(experimentId, ct);
            return run is null ? Results.NotFound() : Results.Ok(LoadoutMapper.ToDto(run));
        });

        api.MapPost("/experiments/{experimentId}/cancel", async (
            string experimentId, IExperimentRepository repo, LoadoutRunnerService runner, CancellationToken ct) =>
        {
            if (await repo.GetRunAsync(experimentId, ct) is null) return Results.NotFound();
            return runner.TryCancel(experimentId)
                ? Results.Ok(new { cancelled = true })
                : Results.Json(new { error = "Experiment is not currently running." }, statusCode: StatusCodes.Status409Conflict);
        });

        api.MapDelete("/experiments/{experimentId}", async (
            string experimentId, IExperimentRepository repo, LoadoutRunnerService runner, CancellationToken ct) =>
        {
            // Grab the tracked task first so we can still await it after TryCancel.
            var completion = runner.WaitForCompletionAsync(experimentId);
            if (runner.TryCancel(experimentId))
                await completion;

            var deleted = await repo.DeleteRunAsync(experimentId, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        });

        api.MapGet("/compare", async (string? ids, IExperimentRepository repo, CancellationToken ct) =>
        {
            var requested = (ids ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct()
                .ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { error = "Provide at least one experiment id via ?ids=a,b." });

            var found = await repo.GetRunsByIdsAsync(requested, ct);
            var byId = found.ToDictionary(r => r.ExperimentId);
            var ordered = requested
                .Where(byId.ContainsKey)
                .Select(id => LoadoutMapper.ToDto(byId[id]))
                .ToList();
            return Results.Ok(new ExperimentComparisonDto(ordered));
        });

        api.MapGet("/experiments/{experimentId}/export.csv", async (
            string experimentId, IExperimentRepository repo, HttpContext ctx, CancellationToken ct) =>
        {
            var run = await repo.GetRunAsync(experimentId, ct);
            if (run is null) return Results.NotFound();

            var samples = await repo.GetSamplesAsync(experimentId, ct);
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"orbit-{experimentId}.csv\"";
            return Results.Text(ExperimentCsvFormatter.Format(run, samples), "text/csv; charset=utf-8");
        });
    }
}
