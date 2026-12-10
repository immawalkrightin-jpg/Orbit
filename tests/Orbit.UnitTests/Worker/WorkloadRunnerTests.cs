using System.Net;
using System.Net.Sockets;
using Orbit.Contracts.Protocol;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Protocol;
using Orbit.WorkerAgent.Runtime;
using Xunit;

namespace Orbit.UnitTests.Worker;

public class WorkloadRunnerTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task WorkerClient_AdvertisesRunner_ExecutesDeployAndStop_AndReportsUnexpectedExit()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var ct = timeout.Token;

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var runner = new FakeRunner();
        var profile = new WorkerProfile("test-node", "Test node", "local", null, null, new List<CapabilityDto>());
        var worker = new WorkerClient(new WorkerClientOptions("127.0.0.1", port, profile), log: _ => { }, runner: runner);
        using var workerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workerTask = worker.RunAsync(workerCts.Token);

        try
        {
            using var server = await listener.AcceptTcpClientAsync(ct);
            var stream = server.GetStream();

            var register = await TcpFrameCodec.ReadAsync(stream, ct);
            Assert.NotNull(register);
            Assert.Equal(MessageType.Register, register.Type);
            var registration = register.GetPayload<RegisterPayload>();
            Assert.Contains(registration.Capabilities, c => c.Key == "runtime.process" && !c.IsSimulated);

            await TcpFrameCodec.WriteAsync(stream,
                ProtocolEnvelope.Create(MessageType.RegisterAck, new RegisterAckPayload(true, "ok", 1)), ct);

            // Deploy -> Ack, then telemetry reports the live workload.
            var deploy = new DeployWorkloadPayload("inst-1", "wl-1", "demo", "process", "orbit-demo-workload",
                null, "/health", 1, 64);
            await TcpFrameCodec.WriteAsync(stream, ProtocolEnvelope.Create(MessageType.DeployWorkload, deploy, "corr-1"), ct);

            var ackFrame = await ReadUntilAsync(stream, f => f.Type == MessageType.DeployWorkloadAck, ct);
            var ack = ackFrame.GetPayload<DeployWorkloadAckPayload>();
            Assert.True(ack.Accepted);
            Assert.Equal("inst-1", ack.InstanceId);
            Assert.Equal("127.0.0.1", ack.Host);
            Assert.Equal(9999, ack.Port);
            Assert.Equal("corr-1", ackFrame.CorrelationId);

            await ReadUntilAsync(stream,
                f => f.Type == MessageType.Telemetry && f.GetPayload<TelemetryPayload>().ActiveWorkloads == 1, ct);

            // Stop -> Stopped status, then telemetry drops back to zero.
            await TcpFrameCodec.WriteAsync(stream,
                ProtocolEnvelope.Create(MessageType.StopWorkload, new StopWorkloadPayload("inst-1", "test"), "corr-2"), ct);

            var stoppedFrame = await ReadUntilAsync(stream, f => f.Type == MessageType.WorkloadStatus, ct);
            var stopped = stoppedFrame.GetPayload<WorkloadStatusPayload>();
            Assert.Equal("Stopped", stopped.Status);
            Assert.Equal("inst-1", stopped.InstanceId);
            Assert.Equal("test-node", stopped.NodeId);

            await ReadUntilAsync(stream,
                f => f.Type == MessageType.Telemetry && f.GetPayload<TelemetryPayload>().ActiveWorkloads == 0, ct);

            // Unexpected exit -> Failed status.
            runner.RaiseUnexpectedExit(new WorkloadExitedEvent("inst-2", 137, "Process exited unexpectedly with code 137"));

            var failedFrame = await ReadUntilAsync(stream, f => f.Type == MessageType.WorkloadStatus, ct);
            var failed = failedFrame.GetPayload<WorkloadStatusPayload>();
            Assert.Equal("Failed", failed.Status);
            Assert.Equal("inst-2", failed.InstanceId);
            Assert.Contains("137", failed.Message);
        }
        finally
        {
            workerCts.Cancel();
            await Task.WhenAny(workerTask, Task.Delay(TimeSpan.FromSeconds(5)));
        }

        Assert.True(runner.StopAllCalled);
    }

    [Fact]
    public async Task LocalProcessRunner_StartsDemoWorkload_ServesHttp_AndStopsCleanly()
    {
        await using var runner = new LocalProcessWorkloadRunner();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        var command = new DeployWorkloadPayload("inst-e2e", "wl-e2e", "demo", "process", "orbit-demo-workload",
            null, "/health", 1, 64);

        var result = await runner.StartAsync(command, CancellationToken.None);
        try
        {
            Assert.True(result.Accepted, result.Message);
            Assert.True(result.Port > 0);
            Assert.True(result.ProcessId > 0);
            Assert.Equal(1, runner.ActiveCount);

            var baseUrl = $"http://127.0.0.1:{result.Port}";
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{baseUrl}/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await http.GetAsync($"{baseUrl}/work?cpuMs=10&memMb=2&delayMs=5")).StatusCode);

            Assert.True(await runner.StopAsync("inst-e2e", "test done", CancellationToken.None));
            Assert.Equal(0, runner.ActiveCount);
            await Assert.ThrowsAnyAsync<Exception>(() => http.GetAsync($"{baseUrl}/health"));
        }
        finally
        {
            await runner.StopAllAsync(CancellationToken.None);
        }
    }

    private static async Task<ProtocolEnvelope> ReadUntilAsync(
        Stream stream, Func<ProtocolEnvelope, bool> match, CancellationToken ct)
    {
        while (await TcpFrameCodec.ReadAsync(stream, ct) is { } frame)
        {
            if (match(frame)) return frame;
        }
        throw new IOException("Connection closed before the expected frame arrived.");
    }

    private sealed class FakeRunner : IWorkloadRunner
    {
        private int _active;

        public string RuntimeName => "process";
        public CapabilityDto AdvertisedCapability => new("runtime.process", "native", false);
        public int ActiveCount => Volatile.Read(ref _active);
        public bool StopAllCalled { get; private set; }

        public event Action<WorkloadExitedEvent>? UnexpectedExit;

        public Task<WorkloadStartResult> StartAsync(DeployWorkloadPayload command, CancellationToken ct)
        {
            Interlocked.Increment(ref _active);
            return Task.FromResult(new WorkloadStartResult(true, "Running", "127.0.0.1", 9999, 1234));
        }

        public Task<bool> StopAsync(string instanceId, string reason, CancellationToken ct)
        {
            Interlocked.Decrement(ref _active);
            return Task.FromResult(true);
        }

        public Task StopAllAsync(CancellationToken ct)
        {
            StopAllCalled = true;
            return Task.CompletedTask;
        }

        public void RaiseUnexpectedExit(WorkloadExitedEvent ev) => UnexpectedExit?.Invoke(ev);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
