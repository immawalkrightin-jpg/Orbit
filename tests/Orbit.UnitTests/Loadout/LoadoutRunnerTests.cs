using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Loadout;
using Orbit.Contracts.Loadout;
using Orbit.Contracts.Nodes;
using Orbit.Contracts.Routing;
using Orbit.Contracts.Workloads;
using Orbit.Domain.Experiments;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;
using Xunit;

namespace Orbit.UnitTests.Loadout;

public sealed class LoadoutRunnerTests : IAsyncLifetime
{
    private const string WorkloadId = "wl-loadout";
    private const string WorkloadName = "loadout-demo";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"orbit-loadout-{Guid.NewGuid():N}.db");
    private readonly FakeBroadcaster _broadcaster = new();
    private MockHttpServer _server = null!;
    private ServiceProvider _provider = null!;
    private LoadoutRunnerService _runner = null!;

    public async Task InitializeAsync()
    {
        _server = new MockHttpServer();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OrbitDbContext>(o => o.UseSqlite($"Data Source={_dbPath};Pooling=False"));
        services.AddScoped<INodeRepository, NodeRepository>();
        services.AddScoped<IWorkloadRepository, WorkloadRepository>();
        services.AddScoped<IRoutingPolicyRepository, RoutingPolicyRepository>();
        services.AddScoped<IExperimentRepository, ExperimentRepository>();
        services.AddSingleton<IRoutingStrategy, RoundRobinRoutingStrategy>();
        services.AddSingleton<IRoutingStrategy, LeastConnectionsRoutingStrategy>();
        services.AddSingleton<IRoutingStrategy, InfrastructureAwareEwmaStrategy>();
        services.AddSingleton<TrafficRouterSelector>();
        _provider = services.BuildServiceProvider();

        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
            await db.Database.EnsureCreatedAsync();

            db.Add(new WorkloadSpec { WorkloadId = WorkloadId, Name = WorkloadName, Artifact = "orbit-demo-workload" });
            db.Add(new WorkerNode { NodeId = "node-a" });
            await db.SaveChangesAsync();
        }

        _runner = new LoadoutRunnerService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _provider.GetRequiredService<TrafficRouterSelector>(),
            _broadcaster,
            NullLogger<LoadoutRunnerService>.Instance);
    }

    public async Task DisposeAsync()
    {
        _runner.Dispose();
        await _server.DisposeAsync();
        await _provider.DisposeAsync();
        foreach (var f in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StartAsync_RunsPacedTraffic_PersistsBatchedSamples_AndComputesMetrics()
    {
        var req = new StartExperimentRequest(
            "paced", WorkloadId, null, TargetRps: 20, Concurrency: 4, DurationSeconds: 2);

        var (dto, error, status) = await _runner.StartAsync(req, _server.BaseUrl, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(202, status);
        Assert.NotNull(dto);

        await _runner.WaitForCompletionAsync(dto!.ExperimentId);

        await using var scope = _provider.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IExperimentRepository>();
        var run = await repo.GetRunAsync(dto.ExperimentId, CancellationToken.None);
        Assert.NotNull(run);

        var result = LoadoutMapper.ToDto(run!);
        Assert.Equal("Completed", result.Status);
        Assert.True(result.Metrics.TotalRequests >= 15, $"TotalRequests was {result.Metrics.TotalRequests}");
        Assert.Equal(0d, result.Metrics.ErrorRatePercent);
        Assert.True(result.Metrics.P50LatencyMs is > 0);
        Assert.True(result.Metrics.P95LatencyMs is > 0);
        Assert.True(result.Metrics.P99LatencyMs is > 0);
        Assert.Contains(result.Metrics.NodeBreakdown, n => n.NodeId == "node-a");

        var samples = await repo.GetSamplesAsync(dto.ExperimentId, CancellationToken.None);
        Assert.Equal(result.Metrics.TotalRequests, samples.Count);

        var csv = ExperimentCsvFormatter.Format(run!, samples);
        Assert.False(string.IsNullOrWhiteSpace(csv));
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(lines.Length > samples.Count, "CSV should contain a header and sample rows.");

        Assert.NotEmpty(_broadcaster.Progress);
        Assert.Contains(_broadcaster.Progress, p => p.ExperimentId == dto.ExperimentId);
    }

    [Fact]
    public async Task TryCancel_StopsActiveExperimentCleanly()
    {
        var req = new StartExperimentRequest(
            "cancel-me", WorkloadId, null, TargetRps: 10, Concurrency: 2, DurationSeconds: 20);

        var (dto, error, _) = await _runner.StartAsync(req, _server.BaseUrl, CancellationToken.None);
        Assert.Null(error);
        Assert.NotNull(dto);

        await Task.Delay(300);

        var sw = Stopwatch.StartNew();
        Assert.True(_runner.TryCancel(dto!.ExperimentId));
        await _runner.WaitForCompletionAsync(dto.ExperimentId);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Cancel took {sw.Elapsed.TotalSeconds:F2}s");

        await using var scope = _provider.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IExperimentRepository>();
        var run = await repo.GetRunAsync(dto.ExperimentId, CancellationToken.None);
        Assert.NotNull(run);
        Assert.Equal(ExperimentStatus.Cancelled, run!.Status);
        Assert.False(_runner.TryCancel(dto.ExperimentId));
    }

    private sealed class FakeBroadcaster : IRealtimeBroadcaster
    {
        private readonly object _gate = new();
        private readonly List<ExperimentProgressDto> _progress = [];

        public IReadOnlyList<ExperimentProgressDto> Progress
        {
            get { lock (_gate) return _progress.ToList(); }
        }

        public Task BroadcastNodeUpdatedAsync(NodeSummaryDto node, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastTelemetryUpdatedAsync(TelemetrySampleDto sample, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastNodeEventLoggedAsync(NodeEventDto nodeEvent, CancellationToken ct = default) => Task.CompletedTask;

        public Task BroadcastExperimentProgressAsync(ExperimentProgressDto progress, CancellationToken ct = default)
        {
            lock (_gate) _progress.Add(progress);
            return Task.CompletedTask;
        }
    }

    /// <summary>Tiny raw-socket HTTP/1.1 server that always answers 200 with Orbit routing headers.</summary>
    private sealed class MockHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        public string BaseUrl { get; }

        public MockHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(() => HandleAsync(client));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private static async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var read = new StringBuilder();
                    while (!read.ToString().Contains("\r\n\r\n"))
                    {
                        var n = await stream.ReadAsync(buffer);
                        if (n == 0) return;
                        read.Append(Encoding.ASCII.GetString(buffer, 0, n));
                    }

                    const string body = "ok";
                    var response =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: text/plain\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "X-Orbit-Target-Node: node-a\r\n" +
                        "X-Orbit-Instance-Id: inst-1\r\n" +
                        "X-Orbit-Upstream-Ms: 5.5\r\n" +
                        "X-Orbit-Retries: 0\r\n" +
                        "Connection: close\r\n\r\n" + body;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
                    await stream.FlushAsync();
                }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _acceptLoop; } catch { /* shutting down */ }
            _cts.Dispose();
        }
    }
}
