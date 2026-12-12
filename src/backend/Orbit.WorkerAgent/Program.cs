using System.Globalization;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Protocol;
using Orbit.WorkerAgent.Runtime;
using Orbit.WorkerAgent.Telemetry;

string Setting(string option, string environmentVariable, string fallback)
{
    var index = Array.IndexOf(args, option);
    if (index >= 0)
    {
        return index + 1 < args.Length
            ? args[index + 1]
            : throw new ArgumentException($"Missing value for {option}.");
    }

    var value = Environment.GetEnvironmentVariable(environmentVariable);
    return string.IsNullOrWhiteSpace(value) ? fallback : value;
}

string host, profilePath, telemetryMode;
string? authToken;
int port;
WorkerProfile profile;
try
{
    host = Setting("--host", "ORBIT_CONTROL_PLANE_HOST", "127.0.0.1");
    profilePath = Setting("--profile", "ORBIT_PROFILE_PATH", "deploy/worker-profiles/worker-a-general.json");

    telemetryMode = Setting("--telemetry-mode", "ORBIT_TELEMETRY_MODE", "virtual").Trim().ToLowerInvariant();
    if (telemetryMode is not ("virtual" or "host"))
        throw new ArgumentException($"Invalid telemetry mode '{telemetryMode}'. Expected 'virtual' or 'host'.");

    var portText = Setting("--port", "ORBIT_CONTROL_PLANE_PORT", "7100");
    if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
        throw new ArgumentException($"Invalid port '{portText}'.");

    var authTokenRaw = Setting("--auth-token", "ORBIT_GATEWAY_TOKEN", "");
    authToken = string.IsNullOrWhiteSpace(authTokenRaw) ? null : authTokenRaw.Trim();

    profile = WorkerProfileLoader.Load(profilePath);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Cannot start worker: {ex.Message}");
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // Let RunAsync unwind instead of killing the process.
    cts.Cancel();
};

Console.WriteLine($"Orbit worker '{profile.NodeId}' -> {host}:{port} (profile: {profilePath}, telemetry: {telemetryMode}" + (authToken is null ? "" : ", auth: token") + ")");
// Disposed on exit, which also stops any workload processes still running.
await using var runner = new LocalProcessWorkloadRunner(log: Console.WriteLine);

IResourceSampler sampler;
if (telemetryMode == "host")
{
    // Real multi-machine LAN: report the actual host's load.
    sampler = new SystemResourceSampler(profile.SimulatedCpuCores, profile.SimulatedRamMb);
}
else
{
    // Isolated virtual server: load comes only from workloads running on this node.
    var totalCores = profile.SimulatedCpuCores ?? Environment.ProcessorCount;
    var totalRamMb = profile.SimulatedRamMb ?? 16384L;
    sampler = new VirtualResourceSampler(
        profile.NodeId, totalCores, totalRamMb,
        () => (runner.ActiveCount, runner.ReservedCpuCores, runner.ReservedRamMb));
}

await new WorkerClient(new WorkerClientOptions(host, port, profile, AuthToken: authToken), sampler: sampler, runner: runner).RunAsync(cts.Token);
return 0;
