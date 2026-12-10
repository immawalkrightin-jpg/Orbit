using System.Diagnostics;
using System.Net.Sockets;
using Orbit.Contracts.Protocol;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Telemetry;

namespace Orbit.WorkerAgent.Protocol;

public record WorkerClientOptions(string Host, int Port, WorkerProfile Profile, TimeSpan? StableSessionReset = null);

public class WorkerClient(
    WorkerClientOptions options,
    IResourceSampler? sampler = null,
    Action<string>? log = null)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(5);

    private readonly IResourceSampler _sampler = sampler
        ?? new SystemResourceSampler(options.Profile.SimulatedCpuCores, options.Profile.SimulatedRamMb);
    private readonly Action<string> _log = log ?? Console.WriteLine;
    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    public async Task RunAsync(CancellationToken ct)
    {
        var backoff = new ReconnectBackoff();
        var stableAfter = options.StableSessionReset ?? TimeSpan.FromSeconds(10);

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
        var receive = ReceiveLoopAsync(stream, writeLock, linked.Token);
        var telemetry = TelemetryLoopAsync(stream, writeLock, ack.HeartbeatIntervalSeconds, linked.Token);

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
        await first;
    }

    private async Task<RegisterAckPayload> RegisterAsync(Stream stream, SemaphoreSlim writeLock, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AckTimeout);

        var profile = options.Profile;
        var resources = _sampler.Sample();
        await SendAsync(stream, writeLock, MessageType.Register, new RegisterPayload(
            profile.NodeId, profile.DisplayName, Environment.MachineName, profile.Region,
            resources.TotalCpuCores, resources.TotalRamMb, profile.Capabilities), timeout.Token);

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

    private async Task ReceiveLoopAsync(Stream stream, SemaphoreSlim writeLock, CancellationToken ct)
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

    private async Task TelemetryLoopAsync(
        Stream stream, SemaphoreSlim writeLock, int intervalSeconds, CancellationToken ct)
    {
        var nodeId = options.Profile.NodeId;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, intervalSeconds)));

        while (await timer.WaitForNextTickAsync(ct))
        {
            var sample = _sampler.Sample();
            await SendAsync(stream, writeLock, MessageType.Telemetry, new TelemetryPayload(
                nodeId, sample.CpuUsagePercent, sample.UsedRamMb, sample.AvailableRamMb, 0), ct);
            await SendAsync(stream, writeLock, MessageType.Heartbeat,
                new HeartbeatPayload(nodeId, (long)_uptime.Elapsed.TotalSeconds), ct);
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
