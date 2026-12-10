using System.Globalization;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Protocol;
using Orbit.WorkerAgent.Runtime;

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

string host, profilePath;
int port;
WorkerProfile profile;
try
{
    host = Setting("--host", "ORBIT_CONTROL_PLANE_HOST", "127.0.0.1");
    profilePath = Setting("--profile", "ORBIT_PROFILE_PATH", "deploy/worker-profiles/worker-a-general.json");

    var portText = Setting("--port", "ORBIT_CONTROL_PLANE_PORT", "7100");
    if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
        throw new ArgumentException($"Invalid port '{portText}'.");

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

Console.WriteLine($"Orbit worker '{profile.NodeId}' -> {host}:{port} (profile: {profilePath})");
// Disposed on exit, which also stops any workload processes still running.
await using var runner = new LocalProcessWorkloadRunner(log: Console.WriteLine);
await new WorkerClient(new WorkerClientOptions(host, port, profile), runner: runner).RunAsync(cts.Token);
return 0;
