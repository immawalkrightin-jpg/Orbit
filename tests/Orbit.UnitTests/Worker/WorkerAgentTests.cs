using System.Net;
using System.Net.Sockets;
using Orbit.Contracts.Protocol;
using Orbit.WorkerAgent.Config;
using Orbit.WorkerAgent.Protocol;
using Orbit.WorkerAgent.Telemetry;
using Xunit;

namespace Orbit.UnitTests.Worker;

public class WorkerAgentTests
{
    [Fact]
    public void Load_ReadsAllThreeProfiles()
    {
        var general = LoadProfile("worker-a-general");
        var gpu = LoadProfile("worker-b-gpu");
        var highMem = LoadProfile("worker-c-highmem");

        Assert.False(Assert.Single(general.Capabilities, c => c.Key == "runtime.dotnet").IsSimulated);
        Assert.True(Assert.Single(gpu.Capabilities, c => c.Key == "gpu.cuda").IsSimulated);
        Assert.Equal(32768L, highMem.SimulatedRamMb);
    }

    [Fact]
    public void Backoff_DoublesUpToCapAndResets()
    {
        var backoff = new ReconnectBackoff(() => 0.5); // Midpoint: no jitter.

        var delays = Enumerable.Range(0, 6).Select(_ => backoff.NextDelay().TotalSeconds).ToArray();
        Assert.Equal(new double[] { 1, 2, 4, 8, 15, 15 }, delays);

        backoff.Reset();
        Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelay());
    }

    [Fact]
    public void Sampler_ReturnsValidReadings()
    {
        var sampler = new SystemResourceSampler();

        foreach (var sample in new[] { sampler.Sample(), sampler.Sample() })
        {
            Assert.True(sample.TotalCpuCores > 0);
            Assert.True(sample.TotalRamMb > 0);
            Assert.InRange(sample.CpuUsagePercent, 0, 100);
            Assert.True(sample.UsedRamMb >= 0);
        }
    }

    [Fact]
    public void Sampler_ScalesMemoryToSimulatedTotals()
    {
        var sample = new SystemResourceSampler(16, 32768).Sample();

        Assert.Equal(16, sample.TotalCpuCores);
        Assert.Equal(32768L, sample.TotalRamMb);
        Assert.Equal(sample.TotalRamMb, sample.UsedRamMb + sample.AvailableRamMb);
    }

    [Fact]
    public async Task Client_RespondsToPingSendsTelemetryAndReconnects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var worker = new WorkerClient(
            new WorkerClientOptions("127.0.0.1", port, LoadProfile("worker-c-highmem")), log: _ => { });
        var run = worker.RunAsync(stop.Token);

        try
        {
            using (var first = await listener.AcceptTcpClientAsync(timeout.Token))
            {
                var stream = first.GetStream();
                await AcceptRegistrationAsync(stream, timeout.Token);

                await TcpFrameCodec.WriteAsync(stream, ProtocolEnvelope.Create(
                    MessageType.Ping, new PingPayload("nonce-1", 1234), "ping-1"), timeout.Token);

                var gotPong = false;
                var gotTelemetry = false;
                while (!gotPong || !gotTelemetry)
                {
                    var frame = await TcpFrameCodec.ReadAsync(stream, timeout.Token);
                    Assert.NotNull(frame);

                    if (frame!.Type == MessageType.Pong)
                    {
                        Assert.Equal("ping-1", frame.CorrelationId);
                        Assert.Equal("nonce-1", frame.GetPayload<PongPayload>().Nonce);
                        gotPong = true;
                    }
                    else if (frame.Type == MessageType.Telemetry)
                    {
                        Assert.Equal("worker-c-highmem", frame.GetPayload<TelemetryPayload>().NodeId);
                        gotTelemetry = true;
                    }
                }
            } // Dropping the socket must trigger a reconnect.

            using var second = await listener.AcceptTcpClientAsync(timeout.Token);
            await AcceptRegistrationAsync(second.GetStream(), timeout.Token);

            stop.Cancel();
            await run.WaitAsync(timeout.Token);
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
        }
    }

    private static async Task AcceptRegistrationAsync(Stream stream, CancellationToken ct)
    {
        var frame = await TcpFrameCodec.ReadAsync(stream, ct);
        Assert.NotNull(frame);
        Assert.Equal(MessageType.Register, frame!.Type);

        var register = frame.GetPayload<RegisterPayload>();
        Assert.Equal("worker-c-highmem", register.NodeId);
        Assert.Equal(32768L, register.TotalRamMb);

        await TcpFrameCodec.WriteAsync(stream, ProtocolEnvelope.Create(
            MessageType.RegisterAck, new RegisterAckPayload(true, "Registered", 1), frame.CorrelationId), ct);
    }

    // Walks up from the test output folder to the repository root.
    private static WorkerProfile LoadProfile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "deploy", "worker-profiles", $"{name}.json");
            if (File.Exists(path)) return WorkerProfileLoader.Load(path);
        }

        throw new FileNotFoundException($"Worker profile '{name}' was not found.");
    }
}
