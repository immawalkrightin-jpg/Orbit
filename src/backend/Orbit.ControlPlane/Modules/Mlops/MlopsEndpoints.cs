using Microsoft.Data.Sqlite;
using Orbit.Contracts.Mlops;
using Orbit.ControlPlane.Modules.Loadout;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.Domain.Experiments;
using Orbit.Domain.Nodes;
using Orbit.Infrastructure.Persistence;

namespace Orbit.ControlPlane.Modules.Mlops;

public static class MlopsEndpoints
{
    public static void MapMlopsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/mlops");

        api.MapGet("/status", async (MlInferenceClient client, CancellationToken ct) =>
            Results.Ok(await client.GetStatusAsync(ct)));

        api.MapGet("/models", async (MlInferenceClient client, CancellationToken ct) =>
            Results.Ok(await client.GetModelInfoAsync(ct)));

        api.MapPost("/retrain", async (
            MlInferenceClient client,
            IConfiguration configuration,
            IHostEnvironment env,
            CancellationToken ct) =>
        {
            var info = await client.RetrainAsync(ResolveDatabasePath(configuration, env), ct);
            return info is null
                ? Results.Json(new { error = "MLOps Python service is offline." }, statusCode: 503)
                : Results.Ok(info);
        });

        api.MapPost("/advisor/chat", async (
            AdvisorChatRequest req,
            INodeRepository nodeRepo,
            IExperimentRepository experimentRepo,
            MlInferenceClient client,
            CancellationToken ct) =>
        {
            if (req is null || string.IsNullOrWhiteSpace(req.Question))
                return Results.BadRequest(new { error = "Question is required." });

            var nodes = (await nodeRepo.GetAllNodesAsync(ct)).Select(n => NodeMapper.ToSummary(n)).ToList();
            var runs = (await experimentRepo.GetRunsAsync(null, 10, ct)).Select(r => LoadoutMapper.ToDto(r)).ToList();
            var question = req.Question.Trim();

            var response = await client.TryAdviseAsync(question, nodes, req.Profile, runs, ct)
                           ?? AnalyticalAdvisorFallback.Build(question, nodes, req.Profile, runs);
            return Results.Ok(response);
        });
    }

    /// <summary>Resolves the SQLite file used by the Control Plane to an absolute path for the Python trainer.</summary>
    private static string? ResolveDatabasePath(IConfiguration configuration, IHostEnvironment env)
    {
        var connection = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connection)) return null;

        var dataSource = new SqliteConnectionStringBuilder(connection).DataSource;
        if (string.IsNullOrWhiteSpace(dataSource)) return null;

        return Path.IsPathRooted(dataSource)
            ? dataSource
            : Path.GetFullPath(Path.Combine(env.ContentRootPath, dataSource));
    }
}
