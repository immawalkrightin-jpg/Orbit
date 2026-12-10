using System.Diagnostics;

// Deterministic HTTP workload used to exercise ORBIT scheduling and load tests.
// Standalone project: intentionally not part of src/backend/Orbit.sln.

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var instanceId = Guid.NewGuid().ToString("N")[..8];
var uptime = Stopwatch.StartNew();

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    instanceId,
    uptimeSeconds = Math.Round(uptime.Elapsed.TotalSeconds, 1),
}));

app.MapGet("/info", () => Results.Ok(new
{
    hostname = Environment.MachineName,
    cpuCount = Environment.ProcessorCount,
    environment = app.Environment.EnvironmentName,
    instanceId,
}));

app.MapGet("/work", async (
    CancellationToken ct,
    int cpuMs = 30,
    int memMb = 8,
    int delayMs = 10,
    double failRate = 0) =>
{
    cpuMs = Math.Clamp(cpuMs, 0, 2000);
    memMb = Math.Clamp(memMb, 0, 256);
    delayMs = Math.Clamp(delayMs, 0, 5000);
    failRate = double.IsNaN(failRate) ? 0 : Math.Clamp(failRate, 0.0, 1.0);

    if (failRate > 0 && Random.Shared.NextDouble() < failRate)
    {
        return Results.Json(
            new { error = "Simulated workload failure", instanceId },
            statusCode: StatusCodes.Status500InternalServerError);
    }

    var total = Stopwatch.StartNew();

    byte[]? buffer = null;
    if (memMb > 0)
    {
        buffer = new byte[memMb * 1024 * 1024];
        // Touch one byte per 4 KiB page so the memory is actually committed.
        for (var i = 0; i < buffer.Length; i += 4096)
        {
            buffer[i] = 1;
        }
    }

    var spin = Stopwatch.StartNew();
    while (spin.ElapsedMilliseconds < cpuMs)
    {
        Thread.SpinWait(64);
    }

    GC.KeepAlive(buffer);
    buffer = null; // Release before the delay; GC reclaims it on its own schedule.

    if (delayMs > 0)
    {
        await Task.Delay(delayMs, ct);
    }

    return Results.Ok(new
    {
        elapsedMs = Math.Round(total.Elapsed.TotalMilliseconds, 1),
        cpuMs,
        memMb,
        delayMs,
        instanceId,
    });
});

app.Run();
