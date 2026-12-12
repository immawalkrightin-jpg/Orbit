using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Orbit.ControlPlane.Hubs;
using Orbit.ControlPlane.Modules.Loadout;
using Orbit.ControlPlane.Modules.Mlops;
using Orbit.ControlPlane.Modules.Nodes;
using Orbit.ControlPlane.Modules.Profiler;
using Orbit.ControlPlane.Modules.Routing;
using Orbit.ControlPlane.Modules.Workloads;
using Orbit.Domain.Experiments;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Scheduling;
using Orbit.Domain.Workloads;
using Orbit.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

var connection = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

builder.Services.AddDbContext<OrbitDbContext>(o => o.UseSqlite(connection));
builder.Services.AddScoped<INodeRepository, NodeRepository>();

// Stage 2: workload scheduling and deployment orchestration
builder.Services.AddScoped<IWorkloadRepository, WorkloadRepository>();
builder.Services.AddSingleton<ISchedulingStrategy, FirstFitStrategy>();
builder.Services.AddSingleton<ISchedulingStrategy, ResourceAwareStrategy>();
builder.Services.AddSingleton<WorkloadScheduler>();

builder.Services.AddSingleton<IRoutingStrategy, RoundRobinRoutingStrategy>();
builder.Services.AddSingleton<IRoutingStrategy, LeastConnectionsRoutingStrategy>();
builder.Services.AddSingleton<IRoutingStrategy, InfrastructureAwareEwmaStrategy>();
builder.Services.AddSingleton<TrafficRouterSelector>();
builder.Services.AddSingleton(_ => new InstanceCircuitBreaker());
builder.Services.AddSingleton<InstanceMetricsTracker>();
builder.Services.AddScoped<IRoutingPolicyRepository, RoutingPolicyRepository>();
builder.Services.AddSingleton<TrafficRouterService>();
builder.Services.AddHostedService<ActiveHealthProberService>();

// Stage 4: LOADOUT experiments (repository, async load generator + endpoints)
builder.Services.AddScoped<IExperimentRepository, ExperimentRepository>();
builder.Services.AddSingleton<LoadoutRunnerService>();

// Stage 5.5A-2: project profiler + analytical escalation simulator
builder.Services.AddSingleton<ProjectSourceScanner>();

// Stage 6B: MLOps integration (Python inference client + predictive scheduling strategy)
builder.Services.Configure<MlopsOptions>(builder.Configuration.GetSection(MlopsOptions.SectionName));
builder.Services.AddSingleton<MlInferenceClient>();
builder.Services.AddSingleton<IMlLatencyPredictor>(sp => sp.GetRequiredService<MlInferenceClient>());
builder.Services.AddSingleton<ISchedulingStrategy, PredictiveScoringStrategy>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins("http://localhost:5173", "http://localhost:3000")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()
    .WithExposedHeaders("X-Orbit-Target-Node", "X-Orbit-Instance-Id", "X-Orbit-Strategy", "X-Orbit-Upstream-Ms", "X-Orbit-Retries")));
builder.Services.Configure<TcpGatewayOptions>(builder.Configuration.GetSection(TcpGatewayOptions.SectionName));
builder.Services.AddSignalR();
builder.Services.AddSingleton<IRealtimeBroadcaster, SignalRRealtimeBroadcaster>();
builder.Services.AddSingleton<NodeHealthEvaluator>();
builder.Services.AddSingleton<WorkerTcpGatewayService>();
builder.Services.AddSingleton<IWorkerCommandDispatcher>(sp => sp.GetRequiredService<WorkerTcpGatewayService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerTcpGatewayService>());
builder.Services.AddScoped<DeploymentOrchestrator>();
builder.Services.AddHostedService<LeaseReaperService>();
builder.Services.AddHostedService<HeartbeatReaperService>();

var app = builder.Build();

// SQLite creates the database file, but not its parent folder.
var dataDirectory = Path.GetDirectoryName(new SqliteConnectionStringBuilder(connection).DataSource);
if (!string.IsNullOrEmpty(dataDirectory))
    Directory.CreateDirectory(dataDirectory);

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<OrbitDbContext>().Database;
    await database.MigrateAsync();
    await database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;");
}

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
app.MapHub<OrbitHub>("/hubs/orbit");
app.MapNodeEndpoints();
app.MapWorkloadEndpoints();
app.MapRoutingEndpoints();
app.MapLoadoutEndpoints();
app.MapProfilerEndpoints();
app.MapMlopsEndpoints();

app.Run();
