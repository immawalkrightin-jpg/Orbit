using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Orbit.Contracts.Protocol;

namespace Orbit.WorkerAgent.Runtime;

public sealed class LocalProcessWorkloadRunner(
    string? repoRoot = null,
    TimeSpan? readinessTimeout = null,
    Action<string>? log = null) : IWorkloadRunner
{
    private const string DemoArtifact = "orbit-demo-workload";
    private const string LoopbackHost = "127.0.0.1";
    private const int MaxParentLevels = 6;

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(1.5) };

    private readonly TimeSpan _readinessTimeout = readinessTimeout ?? TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, RunningInstance> _running = new();

    public string RuntimeName => "process";
    public CapabilityDto AdvertisedCapability => new("runtime.process", "native", IsSimulated: false);
    public int ActiveCount => _running.Count;
    public int ReservedCpuCores => _running.Values.Sum(r => r.ReservedCpuCores);
    public long ReservedRamMb => _running.Values.Sum(r => r.ReservedRamMb);

    public event Action<WorkloadExitedEvent>? UnexpectedExit;

    public async Task<WorkloadStartResult> StartAsync(DeployWorkloadPayload command, CancellationToken ct)
    {
        if (!string.Equals(command.Runtime, RuntimeName, StringComparison.OrdinalIgnoreCase))
            return new WorkloadStartResult(false, $"Runner only supports '{RuntimeName}', not '{command.Runtime}'");
        if (_running.ContainsKey(command.InstanceId))
            return new WorkloadStartResult(false, $"Instance '{command.InstanceId}' is already running");

        var launch = ResolveLaunch(command.Artifact, out var error);
        if (launch is null) return new WorkloadStartResult(false, error!);

        var port = GetFreePort();
        var healthPath = string.IsNullOrWhiteSpace(command.HealthPath)
            ? "/health"
            : command.HealthPath.StartsWith('/') ? command.HealthPath : "/" + command.HealthPath;

        var arguments = $"{launch.ArgumentPrefix}--urls http://{LoopbackHost}:{port}";
        if (!string.IsNullOrWhiteSpace(command.Arguments)) arguments += " " + command.Arguments;

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = launch.FileName,
                Arguments = arguments,
                WorkingDirectory = launch.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        // Always drained, so the child can never block on a full pipe buffer.
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) log?.Invoke($"[{command.InstanceId}] {e.Data}"); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) log?.Invoke($"[{command.InstanceId}] {e.Data}"); };

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return new WorkloadStartResult(false, $"Could not start '{launch.FileName}'");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            process.Dispose();
            return new WorkloadStartResult(false, $"Could not start '{launch.FileName}': {ex.Message}");
        }

        var processId = process.Id;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        string? failure;
        try
        {
            failure = await WaitUntilHealthyAsync(process, $"http://{LoopbackHost}:{port}{healthPath}", healthPath, ct);
        }
        catch (OperationCanceledException)
        {
            KillQuietly(process);
            process.Dispose();
            throw;
        }

        if (failure is not null)
        {
            KillQuietly(process);
            process.Dispose();
            return new WorkloadStartResult(false, failure);
        }

        var entry = new RunningInstance(process, port, Math.Max(0, command.MinCpuCores), Math.Max(0L, command.MinRamMb));
        if (!_running.TryAdd(command.InstanceId, entry))
        {
            KillQuietly(process);
            process.Dispose();
            return new WorkloadStartResult(false, $"Instance '{command.InstanceId}' is already running");
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => OnExited(command.InstanceId, entry);
        // Covers a process that died before the handler was attached; OnExited is idempotent.
        if (HasExited(process)) OnExited(command.InstanceId, entry);

        log?.Invoke($"Started '{command.WorkloadName}' instance {command.InstanceId} on {LoopbackHost}:{port} (pid {processId}).");
        return new WorkloadStartResult(true, "Running", LoopbackHost, port, processId);
    }

    public async Task<bool> StopAsync(string instanceId, string reason, CancellationToken ct)
    {
        if (!_running.TryRemove(instanceId, out var entry)) return false;

        entry.Stopping = true;
        try
        {
            if (!HasExited(entry.Process))
            {
                KillQuietly(entry.Process);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(StopTimeout);
                try
                {
                    await entry.Process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    log?.Invoke($"Instance {instanceId} did not exit within {StopTimeout.TotalSeconds:0}s of being killed.");
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Process already gone or disposed.
        }
        finally
        {
            entry.Process.Dispose();
        }

        log?.Invoke($"Stopped instance {instanceId}: {reason}");
        return true;
    }

    public async Task StopAllAsync(CancellationToken ct)
    {
        var stops = _running.Keys.Select(id => StopAsync(id, "Runner shutting down", ct)).ToArray();
        await Task.WhenAll(stops);
    }

    public async ValueTask DisposeAsync() => await StopAllAsync(CancellationToken.None);

    private void OnExited(string instanceId, RunningInstance entry)
    {
        if (entry.Stopping) return;
        if (!_running.TryRemove(new KeyValuePair<string, RunningInstance>(instanceId, entry))) return;

        var exitCode = -1;
        try { exitCode = entry.Process.ExitCode; }
        catch (InvalidOperationException) { }

        try
        {
            UnexpectedExit?.Invoke(new WorkloadExitedEvent(
                instanceId, exitCode, $"Process exited unexpectedly with code {exitCode}"));
        }
        catch (Exception ex)
        {
            log?.Invoke($"UnexpectedExit handler failed for {instanceId}: {ex.Message}");
        }
        finally
        {
            entry.Process.Dispose();
        }
    }

    private async Task<string?> WaitUntilHealthyAsync(Process process, string url, string healthPath, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (HasExited(process))
                return $"Process exited during startup with code {SafeExitCode(process)}";
            if (clock.Elapsed >= _readinessTimeout)
                return $"Workload did not become healthy at '{healthPath}' within {_readinessTimeout.TotalSeconds:0.#}s";

            try
            {
                using var response = await Http.GetAsync(url, ct);
                if (response.StatusCode == HttpStatusCode.OK) return null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
            {
                // Not listening yet, or the probe timed out; retry until the deadline.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
        }
    }

    private LaunchSpec? ResolveLaunch(string artifact, out string? error)
    {
        error = null;
        string? path;

        if (string.Equals(artifact, DemoArtifact, StringComparison.OrdinalIgnoreCase))
        {
            path = FindDemoWorkload();
            if (path is null)
            {
                error = $"Built '{DemoArtifact}' binary not found";
                return null;
            }
        }
        else if (File.Exists(artifact))
        {
            path = Path.GetFullPath(artifact);
        }
        else
        {
            error = $"Artifact not found: '{artifact}'";
            return null;
        }

        var directory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
        return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? new LaunchSpec("dotnet", $"\"{path}\" ", directory)
            : new LaunchSpec(path, "", directory);
    }

    private string? FindDemoWorkload()
    {
        var directory = new DirectoryInfo(repoRoot ?? Environment.CurrentDirectory);
        for (var level = 0; level <= MaxParentLevels && directory is not null; level++, directory = directory.Parent)
        {
            var binDirectory = Path.Combine(directory.FullName, "workloads", "orbit-demo-workload", "bin", "Debug", "net8.0");
            var exe = Path.Combine(binDirectory, "Orbit.DemoWorkload.exe");
            var dll = Path.Combine(binDirectory, "Orbit.DemoWorkload.dll");

            if (OperatingSystem.IsWindows() && File.Exists(exe)) return exe;
            if (File.Exists(dll)) return dll;
        }
        return null;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch (InvalidOperationException) { return -1; }
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already exited or not killable; nothing more to do.
        }
    }

    private sealed record LaunchSpec(string FileName, string ArgumentPrefix, string WorkingDirectory);

    private sealed class RunningInstance(Process process, int port, int reservedCpuCores, long reservedRamMb)
    {
        public Process Process { get; } = process;
        public string Host => LoopbackHost;
        public int Port { get; } = port;
        public int ReservedCpuCores { get; } = reservedCpuCores;
        public long ReservedRamMb { get; } = reservedRamMb;
        public volatile bool Stopping;
    }
}
