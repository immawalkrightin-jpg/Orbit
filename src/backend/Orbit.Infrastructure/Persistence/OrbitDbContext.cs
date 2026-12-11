using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Orbit.Domain.Experiments;
using Orbit.Domain.Nodes;
using Orbit.Domain.Routing;
using Orbit.Domain.Workloads;

namespace Orbit.Infrastructure.Persistence;

public class OrbitDbContext(DbContextOptions<OrbitDbContext> options) : DbContext(options)
{
    public DbSet<WorkerNode> Nodes => Set<WorkerNode>();
    public DbSet<NodeCapability> Capabilities => Set<NodeCapability>();
    public DbSet<NodeTelemetrySnapshot> Telemetry => Set<NodeTelemetrySnapshot>();
    public DbSet<NodeEvent> Events => Set<NodeEvent>();

    // Stage 2: workload scheduling
    public DbSet<WorkloadSpec> Workloads => Set<WorkloadSpec>();
    public DbSet<DeploymentInstance> Deployments => Set<DeploymentInstance>();
    public DbSet<ResourceLease> Leases => Set<ResourceLease>();
    public DbSet<PlacementDecision> PlacementDecisions => Set<PlacementDecision>();

    public DbSet<WorkloadRoutingPolicy> RoutingPolicies => Set<WorkloadRoutingPolicy>();

    // Stage 4: LOADOUT experiments
    public DbSet<ExperimentRun> Experiments => Set<ExperimentRun>();
    public DbSet<ExperimentSample> ExperimentSamples => Set<ExperimentSample>();

    // SQLite cannot ORDER BY DateTimeOffset, so timestamps are stored as UTC ticks.
    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));

    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<WorkerNode>(e =>
        {
            e.ToTable("worker_nodes");
            e.HasKey(x => x.NodeId);
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.DisplayName).HasColumnName("display_name");
            e.Property(x => x.Hostname).HasColumnName("hostname");
            e.Property(x => x.Region).HasColumnName("region");
            e.Property(x => x.TotalCpuCores).HasColumnName("total_cpu_cores");
            e.Property(x => x.TotalRamMb).HasColumnName("total_ram_mb");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.LastSeenUtc).HasColumnName("last_seen_utc");
            e.Property(x => x.LastRttMs).HasColumnName("last_rtt_ms");
            e.Property(x => x.LatestCpuPercent).HasColumnName("latest_cpu_percent");
            e.Property(x => x.LatestUsedRamMb).HasColumnName("latest_used_ram_mb");
            e.Property(x => x.RegisteredAtUtc).HasColumnName("registered_at_utc");
            e.HasMany(x => x.Capabilities).WithOne().HasForeignKey(c => c.NodeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<NodeCapability>(e =>
        {
            e.ToTable("node_capabilities");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.Key).HasColumnName("key");
            e.Property(x => x.Value).HasColumnName("value");
            e.Property(x => x.IsSimulated).HasColumnName("is_simulated");
            e.HasIndex(x => new { x.NodeId, x.Key }).IsUnique();
        });

        model.Entity<NodeTelemetrySnapshot>(e =>
        {
            e.ToTable("node_telemetry_snapshots");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.CapturedAtUtc).HasColumnName("captured_at_utc");
            e.Property(x => x.CpuUsagePercent).HasColumnName("cpu_usage_percent");
            e.Property(x => x.UsedRamMb).HasColumnName("used_ram_mb");
            e.Property(x => x.AvailableRamMb).HasColumnName("available_ram_mb");
            e.Property(x => x.RttMs).HasColumnName("rtt_ms");
            e.HasOne<WorkerNode>().WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.NodeId, x.CapturedAtUtc }).IsDescending(false, true);
        });

        model.Entity<NodeEvent>(e =>
        {
            e.ToTable("node_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.EventType).HasColumnName("event_type").HasConversion<string>();
            e.Property(x => x.Message).HasColumnName("message");
            e.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
            e.HasOne<WorkerNode>().WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.OccurredAtUtc).IsDescending();
        });

        // ---------------- Stage 2: workload scheduling ----------------

        model.Entity<WorkloadSpec>(e =>
        {
            e.ToTable("workload_specs");
            e.HasKey(x => x.WorkloadId);
            e.Property(x => x.WorkloadId).HasColumnName("workload_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Runtime).HasColumnName("runtime");
            e.Property(x => x.Artifact).HasColumnName("artifact");
            e.Property(x => x.Arguments).HasColumnName("arguments");
            e.Property(x => x.HealthPath).HasColumnName("health_path");
            e.Property(x => x.Replicas).HasColumnName("replicas");
            e.Property(x => x.MinCpuCores).HasColumnName("min_cpu_cores");
            e.Property(x => x.MinRamMb).HasColumnName("min_ram_mb");
            e.Property(x => x.RequiredCapabilitiesJson).HasColumnName("required_capabilities_json");
            e.Property(x => x.ExclusiveGpu).HasColumnName("exclusive_gpu");
            e.Property(x => x.PreferLowLoad).HasColumnName("prefer_low_load");
            e.Property(x => x.PreferLowRtt).HasColumnName("prefer_low_rtt");
            e.Property(x => x.SchedulingStrategy).HasColumnName("scheduling_strategy");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.HasIndex(x => x.Name).IsUnique();
        });

        model.Entity<DeploymentInstance>(e =>
        {
            e.ToTable("deployment_instances");
            e.HasKey(x => x.InstanceId);
            e.Property(x => x.InstanceId).HasColumnName("instance_id");
            e.Property(x => x.WorkloadId).HasColumnName("workload_id");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.Host).HasColumnName("host");
            e.Property(x => x.Port).HasColumnName("port");
            e.Property(x => x.ProcessId).HasColumnName("process_id");
            e.Property(x => x.Message).HasColumnName("message");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasOne<WorkloadSpec>().WithMany().HasForeignKey(x => x.WorkloadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<WorkerNode>().WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lease).WithOne().HasForeignKey<ResourceLease>(l => l.InstanceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.WorkloadId, x.Status });
            e.HasIndex(x => x.NodeId);
        });

        model.Entity<ResourceLease>(e =>
        {
            e.ToTable("resource_leases");
            e.HasKey(x => x.LeaseId);
            e.Property(x => x.LeaseId).HasColumnName("lease_id");
            e.Property(x => x.InstanceId).HasColumnName("instance_id");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.ReservedCpuCores).HasColumnName("reserved_cpu_cores");
            e.Property(x => x.ReservedRamMb).HasColumnName("reserved_ram_mb");
            e.Property(x => x.ExclusiveGpu).HasColumnName("exclusive_gpu");
            e.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
            e.Property(x => x.IsActive).HasColumnName("is_active");
            e.HasIndex(x => x.InstanceId).IsUnique();
            e.HasOne<WorkerNode>().WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.NodeId, x.IsActive, x.ExpiresAtUtc });
        });

        model.Entity<WorkloadRoutingPolicy>(e =>
        {
            e.ToTable("workload_routing_policies");
            e.HasKey(x => x.WorkloadId);
            e.Property(x => x.WorkloadId).HasColumnName("workload_id");
            e.Property(x => x.Strategy).HasColumnName("strategy");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasOne<WorkloadSpec>().WithMany().HasForeignKey(x => x.WorkloadId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PlacementDecision>(e =>
        {
            e.ToTable("placement_decisions");
            e.HasKey(x => x.DecisionId);
            e.Property(x => x.DecisionId).HasColumnName("decision_id");
            e.Property(x => x.WorkloadId).HasColumnName("workload_id");
            e.Property(x => x.StrategyName).HasColumnName("strategy_name");
            e.Property(x => x.SelectedNodeId).HasColumnName("selected_node_id");
            e.Property(x => x.Succeeded).HasColumnName("succeeded");
            e.Property(x => x.Summary).HasColumnName("summary");
            e.Property(x => x.EvaluationsJson).HasColumnName("evaluations_json");
            e.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc");
            e.HasOne<WorkloadSpec>().WithMany().HasForeignKey(x => x.WorkloadId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.WorkloadId, x.DecidedAtUtc }).IsDescending(false, true);
        });

        // ---------------- Stage 4: LOADOUT experiments ----------------

        model.Entity<ExperimentRun>(e =>
        {
            e.ToTable("experiment_runs");
            e.HasKey(x => x.ExperimentId);
            e.Property(x => x.ExperimentId).HasColumnName("experiment_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.WorkloadId).HasColumnName("workload_id");
            e.Property(x => x.WorkloadName).HasColumnName("workload_name");
            e.Property(x => x.SchedulingStrategy).HasColumnName("scheduling_strategy");
            e.Property(x => x.RoutingStrategy).HasColumnName("routing_strategy");
            e.Property(x => x.TargetRps).HasColumnName("target_rps");
            e.Property(x => x.Concurrency).HasColumnName("concurrency");
            e.Property(x => x.DurationSeconds).HasColumnName("duration_seconds");
            e.Property(x => x.RampUpSeconds).HasColumnName("ramp_up_seconds");
            e.Property(x => x.RequestPath).HasColumnName("request_path");
            e.Property(x => x.InjectFaultAtSecond).HasColumnName("inject_fault_at_second");
            e.Property(x => x.FaultInjected).HasColumnName("fault_injected");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.Message).HasColumnName("message");
            e.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
            e.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
            e.Property(x => x.TotalRequests).HasColumnName("total_requests");
            e.Property(x => x.SucceededRequests).HasColumnName("succeeded_requests");
            e.Property(x => x.FailedRequests).HasColumnName("failed_requests");
            e.Property(x => x.ErrorRatePercent).HasColumnName("error_rate_percent");
            e.Property(x => x.AchievedRps).HasColumnName("achieved_rps");
            e.Property(x => x.AvgLatencyMs).HasColumnName("avg_latency_ms");
            e.Property(x => x.P50LatencyMs).HasColumnName("p50_latency_ms");
            e.Property(x => x.P95LatencyMs).HasColumnName("p95_latency_ms");
            e.Property(x => x.P99LatencyMs).HasColumnName("p99_latency_ms");
            e.Property(x => x.NodeImbalanceStdDev).HasColumnName("node_imbalance_std_dev");
            e.Property(x => x.NodeBreakdownJson).HasColumnName("node_breakdown_json");
            e.HasOne<WorkloadSpec>().WithMany().HasForeignKey(x => x.WorkloadId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.StartedAtUtc).IsDescending();
            e.HasIndex(x => new { x.WorkloadId, x.StartedAtUtc }).IsDescending(false, true);
        });

        model.Entity<ExperimentSample>(e =>
        {
            e.ToTable("experiment_samples");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.ExperimentId).HasColumnName("experiment_id");
            e.Property(x => x.CapturedAtUtc).HasColumnName("captured_at_utc");
            e.Property(x => x.NodeId).HasColumnName("node_id");
            e.Property(x => x.InstanceId).HasColumnName("instance_id");
            e.Property(x => x.NodeCpuPercent).HasColumnName("node_cpu_percent");
            e.Property(x => x.NodeUsedRamMb).HasColumnName("node_used_ram_mb");
            e.Property(x => x.NodeRttMs).HasColumnName("node_rtt_ms");
            e.Property(x => x.TargetRps).HasColumnName("target_rps");
            e.Property(x => x.Concurrency).HasColumnName("concurrency");
            e.Property(x => x.LatencyMs).HasColumnName("latency_ms");
            e.Property(x => x.UpstreamMs).HasColumnName("upstream_ms");
            e.Property(x => x.HttpStatusCode).HasColumnName("http_status_code");
            e.Property(x => x.Retries).HasColumnName("retries");
            e.Property(x => x.Succeeded).HasColumnName("succeeded");
            e.HasOne<ExperimentRun>().WithMany().HasForeignKey(x => x.ExperimentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ExperimentId, x.CapturedAtUtc });
        });
    }
}
