using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using Orbit.Contracts.Protocol;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Runtime;
using Orbit.WorkerAgent.Telemetry;

namespace Orbit.WorkerAgent.Protocol;

public record WorkerClientOptions(string Host, int Port, WorkerProfile Profile, TimeSpan? StableSessionReset = null, string? AuthToken = null);

public class WorkerClient(
    WorkerClientOptions options,
    IResourceSampler? sampler = null,
    Action<string>? log = null,
    IWorkloadRunner? runner = null)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(5);

    private readonly IResourceSampler _sampler = sampler
        ?? new SystemResourceSampler(options.Profile.SimulatedCpuCores, options.Profile.SimulatedRamMb);
    private readonly Action<string> _log = log ?? Console.WriteLine;
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private IWorkloadRunner? _runner = runner;

    private IWorkloadRunner Runner => _runner ??= new LocalProcessWorkloadRunner(log: _log);

    public async Task RunAsync(CancellationToken ct)
    {
        var backoff = new ReconnectBackoff();
        var stableAfter = options.StableSessionReset ?? TimeSpan.FromSeconds(10);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Runs from the RegisterAck, so slow failed handshakes never count as a stable session.
                var session = new Stopwatch();
                try
                {
                    await RunSessionAsync(session, ct);
                    _log("Control plane closed the connection.");
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    _log("Connection attempt timed out.");
                }
                catch (Exception ex)
                {
                    _log($"Connection failed: {ex.Message}");
                }

                if (ct.IsCancellationRequested) break;

                if (session.IsRunning && session.Elapsed >= stableAfter)
                {
                    backoff.Reset();
                    _log("Reconnecting now.");
                    continue;
                }

                var delay = backoff.NextDelay();
                _log($"Reconnecting in {delay.TotalSeconds:0.0}s.");
                try
                {
                    await Task.Delay(delay, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            // Ctrl+C must not leave orphan workload processes behind.
            await Runner.StopAllAsync(CancellationToken.None);
        }

        _log("Worker stopped.");
    }

    private async Task RunSessionAsync(Stopwatch session, CancellationToken ct)
    {
        using var client = new TcpClient { NoDelay = true };
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connect.CancelAfter(ConnectTimeout);
            await client.ConnectAsync(options.Host, options.Port, connect.Token);
        }

        var stream = client.GetStream();
        using var writeLock = new SemaphoreSlim(1, 1);
        var ack = await RegisterAsync(stream, writeLock, ct);

        session.Start();
        _log($"Registered with {options.Host}:{options.Port}: {ack.Message}");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token; // The source is disposed before late callbacks may run.
        var commands = new ConcurrentDictionary<Task, byte>();

        Action<WorkloadExitedEvent> onExit = ev => Track(commands, ReportExitAsync(stream, writeLock, ev, token));
        Runner.UnexpectedExit += onExit;
        try
        {
            var receive = ReceiveLoopAsync(stream, writeLock, commands, token);
            var telemetry = TelemetryLoopAsync(stream, writeLock, ack.HeartbeatIntervalSeconds, token);

            var first = await Task.WhenAny(receive, telemetry);
            linked.Cancel();
            try
            {
                await Task.WhenAll(receive, telemetry);
            }
            catch (Exception)
            {
                // Both tasks are now finished; only the one that ended the session matters.
            }
            try
            {
                await Task.WhenAll(commands.Keys.ToArray());
            }
            catch (Exception)
            {
                // Command handlers report their own failures.
            }
            await first;
        }
        finally
        {
            Runner.UnexpectedExit -= onExit;
        }
    }

    private async Task<RegisterAckPayload> RegisterAsync(Stream stream, SemaphoreSlim writeLock, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AckTimeout);

        var profile = options.Profile;
        var resources = _sampler.Sample();

        var capabilities = new List<CapabilityDto>(profile.Capabilities ?? []);
        var advertised = Runner.AdvertisedCapability;
        if (!capabilities.Any(c => string.Equals(c.Key, advertised.Key, StringComparison.OrdinalIgnoreCase)))
            capabilities.Add(advertised);

        await SendAsync(stream, writeLock, MessageType.Register, new RegisterPayload(
            profile.NodeId, profile.DisplayName, Environment.MachineName, profile.Region,
            resources.TotalCpuCores, resources.TotalRamMb, capabilities, options.AuthToken), timeout.Token);

        var reply = await TcpFrameCodec.ReadAsync(stream, timeout.Token)
            ?? throw new IOException("Connection closed before registration was acknowledged.");

        if (reply.Type == MessageType.Error)
        {
            var error = reply.GetPayload<ErrorPayload>();
            throw new InvalidOperationException($"Registration failed: {error.Code}: {error.Message}");
        }
        if (reply.Type != MessageType.RegisterAck)
            throw new InvalidOperationException($"Expected RegisterAck but received {reply.Type}.");

        var ack = reply.GetPayload<RegisterAckPayload>();
        if (!ack.Accepted)
            throw new InvalidOperationException($"Registration rejected: {ack.Message}");
        return ack;
    }

    private async Task ReceiveLoopAsync(
        Stream stream, SemaphoreSlim writeLock, ConcurrentDictionary<Task, byte> commands, CancellationToken ct)
    {
        while (await TcpFrameCodec.ReadAsync(stream, ct) is { } frame)
        {
            switch (frame.Type)
            {
                case MessageType.Ping:
                    var ping = frame.GetPayload<PingPayload>();
                    await SendAsync(stream, writeLock, MessageType.Pong,
                        new PongPayload(options.Profile.NodeId, ping.Nonce, ping.SentUnixMs), ct, frame.CorrelationId);
                    break;
                case MessageType.DeployWorkload:
                    // Off the receive loop, so health probing never delays Ping/Pong.
                    var deploy = frame.GetPayload<DeployWorkloadPayload>();
                    Track(commands, HandleDeployAsync(stream, writeLock, deploy, frame.CorrelationId, ct));
                    break;
                case MessageType.StopWorkload:
                    var stop = frame.GetPayload<StopWorkloadPayload>();
                    Track(commands, HandleStopAsync(stream, writeLock, stop, frame.CorrelationId, ct));
                    break;
                case MessageType.Error:
                    var error = frame.GetPayload<ErrorPayload>();
                    _log($"Control plane error {error.Code}: {error.Message}");
                    break;
                default:
                    _log($"Ignoring unexpected {frame.Type} frame.");
                    break;
            }
        }
    }

    private async Task HandleDeployAsync(
        Stream stream, SemaphoreSlim writeLock, DeployWorkloadPayload cmd, string? correlationId, CancellationToken ct)
    {
        WorkloadStartResult result;
        try
        {
            result = await Runner.StartAsync(cmd, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _log($"Deploy of {cmd.InstanceId} failed: {ex.Message}");
            result = new WorkloadStartResult(false, $"Failed to start workload: {ex.Message}");
        }

        await TrySendAsync(stream, writeLock, MessageType.DeployWorkloadAck,
            new DeployWorkloadAckPayload(cmd.InstanceId, result.Accepted, result.Message, result.Host, result.Port, result.ProcessId),
            ct, correlationId);
    }

    private async Task HandleStopAsync(
        Stream stream, SemaphoreSlim writeLock, StopWorkloadPayload cmd, string? correlationId, CancellationToken ct)
    {
        try
        {
            await Runner.StopAsync(cmd.InstanceId, cmd.Reason, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _log($"Stop of {cmd.InstanceId} failed: {ex.Message}");
        }

        await TrySendAsync(stream, writeLock, MessageType.WorkloadStatus,
            new WorkloadStatusPayload(cmd.InstanceId, options.Profile.NodeId, "Stopped", null, null, null, $"Stopped: {cmd.Reason}"),
            ct, correlationId);
    }

    private Task ReportExitAsync(Stream stream, SemaphoreSlim writeLock, WorkloadExitedEvent ev, CancellationToken ct)
    {
        _log($"Workload {ev.InstanceId} exited unexpectedly: {ev.Message}");
        return TrySendAsync(stream, writeLock, MessageType.WorkloadStatus,
            new WorkloadStatusPayload(ev.InstanceId, options.Profile.NodeId, "Failed", null, null, null, ev.Message), ct);
    }

    private async Task TelemetryLoopAsync(
        Stream stream, SemaphoreSlim writeLock, int intervalSeconds, CancellationToken ct)
    {
        var nodeId = options.Profile.NodeId;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, intervalSeconds)));

        while (await timer.WaitForNextTickAsync(ct))
        {
            var sample = _sampler.Sample();
            await SendAsync(stream, writeLock, MessageType.Telemetry, new TelemetryPayload(
                nodeId, sample.CpuUsagePercent, sample.UsedRamMb, sample.AvailableRamMb, Runner.ActiveCount), ct);
            await SendAsync(stream, writeLock, MessageType.Heartbeat,
                new HeartbeatPayload(nodeId, (long)_uptime.Elapsed.TotalSeconds), ct);
        }
    }

    private static void Track(ConcurrentDictionary<Task, byte> commands, Task task)
    {
        commands.TryAdd(task, 0);
        _ = task.ContinueWith(t => commands.TryRemove(t, out _), TaskScheduler.Default);
    }

    // For background replies: a dropped connection is not an error worth surfacing.
    private async Task TrySendAsync<T>(
        Stream stream, SemaphoreSlim writeLock, MessageType type, T payload,
        CancellationToken ct, string? correlationId = null)
    {
        try
        {
            await SendAsync(stream, writeLock, type, payload, ct, correlationId);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            _log($"Could not send {type}: {ex.Message}");
        }
    }

    private static async Task SendAsync<T>(
        Stream stream, SemaphoreSlim writeLock, MessageType type, T payload,
        CancellationToken ct, string? correlationId = null)
    {
        await writeLock.WaitAsync(ct);
        try
        {
            await TcpFrameCodec.WriteAsync(stream, ProtocolEnvelope.Create(type, payload, correlationId), ct);
        }
        finally
        {
            writeLock.Release();
        }
    }
}
