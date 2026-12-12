using Orbit.Contracts.Profiler;
using Orbit.Domain.Profiler;
using Orbit.Domain.Workloads;

namespace Orbit.ControlPlane.Modules.Profiler;

public static class ProfilerEndpoints
{
    public static void MapProfilerEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/profiler");

        api.MapGet("/presets", (ProjectSourceScanner scanner) => Results.Ok(scanner.GetPresets()));

        api.MapPost("/analyze", async (AnalyzeProjectRequest req, ProjectSourceScanner scanner, CancellationToken ct) =>
        {
            var (input, error, status) = await scanner.ScanAsync(req, ct);
            if (error is not null || input is null)
                return Results.Json(new { error = error ?? "Scan failed." }, statusCode: error is null ? 500 : status);

            return Results.Ok(ProjectProfiler.Analyze(input));
        });

        api.MapPost("/escalate", async (EscalateSimulationRequest req, IWorkloadRepository workloads, CancellationToken ct) =>
        {
            if (req?.Profile is null)
                return Results.BadRequest(new { error = "Profile is required." });

            var snapshots = (await workloads.GetNodeCapacitySnapshotsAsync(DateTimeOffset.UtcNow, ct)).ToList();
            return Results.Ok(EscalationSimulator.Simulate(req.Profile, snapshots, req.RpsTiers, req.OptimizationSimulation));
        });
    }
}
