
using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Orbit.Infrastructure.Persistence;

#nullable disable

namespace Orbit.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(OrbitDbContext))]
    [Migration("20261211091130_Stage4_LoadoutExperiments")]
    partial class Stage4_LoadoutExperiments
    {
        protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
#pragma warning disable 612, 618
            modelBuilder.HasAnnotation("ProductVersion", "8.0.34");

            modelBuilder.Entity("Orbit.Domain.Experiments.ExperimentRun", b =>
                {
                    b.Property<string>("ExperimentId")
                        .HasColumnType("TEXT")
                        .HasColumnName("experiment_id");

                    b.Property<double>("AchievedRps")
                        .HasColumnType("REAL")
                        .HasColumnName("achieved_rps");

                    b.Property<double?>("AvgLatencyMs")
                        .HasColumnType("REAL")
                        .HasColumnName("avg_latency_ms");

                    b.Property<long?>("CompletedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("completed_at_utc");

                    b.Property<int>("Concurrency")
                        .HasColumnType("INTEGER")
                        .HasColumnName("concurrency");

                    b.Property<int>("DurationSeconds")
                        .HasColumnType("INTEGER")
                        .HasColumnName("duration_seconds");

                    b.Property<double>("ErrorRatePercent")
                        .HasColumnType("REAL")
                        .HasColumnName("error_rate_percent");

                    b.Property<long>("FailedRequests")
                        .HasColumnType("INTEGER")
                        .HasColumnName("failed_requests");

                    b.Property<bool>("FaultInjected")
                        .HasColumnType("INTEGER")
                        .HasColumnName("fault_injected");

                    b.Property<int?>("InjectFaultAtSecond")
                        .HasColumnType("INTEGER")
                        .HasColumnName("inject_fault_at_second");

                    b.Property<string>("Message")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("message");

                    b.Property<string>("Name")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("name");

                    b.Property<string>("NodeBreakdownJson")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_breakdown_json");

                    b.Property<double?>("NodeImbalanceStdDev")
                        .HasColumnType("REAL")
                        .HasColumnName("node_imbalance_std_dev");

                    b.Property<double?>("P50LatencyMs")
                        .HasColumnType("REAL")
                        .HasColumnName("p50_latency_ms");

                    b.Property<double?>("P95LatencyMs")
                        .HasColumnType("REAL")
                        .HasColumnName("p95_latency_ms");

                    b.Property<double?>("P99LatencyMs")
                        .HasColumnType("REAL")
                        .HasColumnName("p99_latency_ms");

                    b.Property<int>("RampUpSeconds")
                        .HasColumnType("INTEGER")
                        .HasColumnName("ramp_up_seconds");

                    b.Property<string>("RequestPath")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("request_path");

                    b.Property<string>("RoutingStrategy")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("routing_strategy");

                    b.Property<string>("SchedulingStrategy")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("scheduling_strategy");

                    b.Property<long>("StartedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("started_at_utc");

                    b.Property<string>("Status")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("status");

                    b.Property<long>("SucceededRequests")
                        .HasColumnType("INTEGER")
                        .HasColumnName("succeeded_requests");

                    b.Property<int>("TargetRps")
                        .HasColumnType("INTEGER")
                        .HasColumnName("target_rps");

                    b.Property<long>("TotalRequests")
                        .HasColumnType("INTEGER")
                        .HasColumnName("total_requests");

                    b.Property<string>("WorkloadId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_id");

                    b.Property<string>("WorkloadName")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_name");

                    b.HasKey("ExperimentId");

                    b.HasIndex("StartedAtUtc")
                        .IsDescending();

                    b.HasIndex("WorkloadId", "StartedAtUtc")
                        .IsDescending(false, true);

                    b.ToTable("experiment_runs", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Experiments.ExperimentSample", b =>
                {
                    b.Property<long>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("INTEGER")
                        .HasColumnName("id");

                    b.Property<long>("CapturedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("captured_at_utc");

                    b.Property<int>("Concurrency")
                        .HasColumnType("INTEGER")
                        .HasColumnName("concurrency");

                    b.Property<string>("ExperimentId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("experiment_id");

                    b.Property<int>("HttpStatusCode")
                        .HasColumnType("INTEGER")
                        .HasColumnName("http_status_code");

                    b.Property<string>("InstanceId")
                        .HasColumnType("TEXT")
                        .HasColumnName("instance_id");

                    b.Property<double>("LatencyMs")
                        .HasColumnType("REAL")
                        .HasColumnName("latency_ms");

                    b.Property<double?>("NodeCpuPercent")
                        .HasColumnType("REAL")
                        .HasColumnName("node_cpu_percent");

                    b.Property<string>("NodeId")
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<double?>("NodeRttMs")
                        .HasColumnType("REAL")
                        .HasColumnName("node_rtt_ms");

                    b.Property<long?>("NodeUsedRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("node_used_ram_mb");

                    b.Property<int>("Retries")
                        .HasColumnType("INTEGER")
                        .HasColumnName("retries");

                    b.Property<bool>("Succeeded")
                        .HasColumnType("INTEGER")
                        .HasColumnName("succeeded");

                    b.Property<int>("TargetRps")
                        .HasColumnType("INTEGER")
                        .HasColumnName("target_rps");

                    b.Property<double?>("UpstreamMs")
                        .HasColumnType("REAL")
                        .HasColumnName("upstream_ms");

                    b.HasKey("Id");

                    b.HasIndex("ExperimentId", "CapturedAtUtc");

                    b.ToTable("experiment_samples", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeCapability", b =>
                {
                    b.Property<long>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("INTEGER")
                        .HasColumnName("id");

                    b.Property<bool>("IsSimulated")
                        .HasColumnType("INTEGER")
                        .HasColumnName("is_simulated");

                    b.Property<string>("Key")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("key");

                    b.Property<string>("NodeId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<string>("Value")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("value");

                    b.HasKey("Id");

                    b.HasIndex("NodeId", "Key")
                        .IsUnique();

                    b.ToTable("node_capabilities", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeEvent", b =>
                {
                    b.Property<long>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("INTEGER")
                        .HasColumnName("id");

                    b.Property<string>("EventType")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("event_type");

                    b.Property<string>("Message")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("message");

                    b.Property<string>("NodeId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<long>("OccurredAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("occurred_at_utc");

                    b.HasKey("Id");

                    b.HasIndex("NodeId");

                    b.HasIndex("OccurredAtUtc")
                        .IsDescending();

                    b.ToTable("node_events", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeTelemetrySnapshot", b =>
                {
                    b.Property<long>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("INTEGER")
                        .HasColumnName("id");

                    b.Property<long>("AvailableRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("available_ram_mb");

                    b.Property<long>("CapturedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("captured_at_utc");

                    b.Property<double>("CpuUsagePercent")
                        .HasColumnType("REAL")
                        .HasColumnName("cpu_usage_percent");

                    b.Property<string>("NodeId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<double?>("RttMs")
                        .HasColumnType("REAL")
                        .HasColumnName("rtt_ms");

                    b.Property<long>("UsedRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("used_ram_mb");

                    b.HasKey("Id");

                    b.HasIndex("NodeId", "CapturedAtUtc")
                        .IsDescending(false, true);

                    b.ToTable("node_telemetry_snapshots", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.WorkerNode", b =>
                {
                    b.Property<string>("NodeId")
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<string>("DisplayName")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("display_name");

                    b.Property<string>("Hostname")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("hostname");

                    b.Property<double?>("LastRttMs")
                        .HasColumnType("REAL")
                        .HasColumnName("last_rtt_ms");

                    b.Property<long>("LastSeenUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("last_seen_utc");

                    b.Property<double?>("LatestCpuPercent")
                        .HasColumnType("REAL")
                        .HasColumnName("latest_cpu_percent");

                    b.Property<long?>("LatestUsedRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("latest_used_ram_mb");

                    b.Property<string>("Region")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("region");

                    b.Property<long>("RegisteredAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("registered_at_utc");

                    b.Property<string>("Status")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("status");

                    b.Property<int>("TotalCpuCores")
                        .HasColumnType("INTEGER")
                        .HasColumnName("total_cpu_cores");

                    b.Property<long>("TotalRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("total_ram_mb");

                    b.HasKey("NodeId");

                    b.ToTable("worker_nodes", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Routing.WorkloadRoutingPolicy", b =>
                {
                    b.Property<string>("WorkloadId")
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_id");

                    b.Property<string>("Strategy")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("strategy");

                    b.Property<long>("UpdatedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("updated_at_utc");

                    b.HasKey("WorkloadId");

                    b.ToTable("workload_routing_policies", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.DeploymentInstance", b =>
                {
                    b.Property<string>("InstanceId")
                        .HasColumnType("TEXT")
                        .HasColumnName("instance_id");

                    b.Property<long>("CreatedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("created_at_utc");

                    b.Property<string>("Host")
                        .HasColumnType("TEXT")
                        .HasColumnName("host");

                    b.Property<string>("Message")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("message");

                    b.Property<string>("NodeId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<int?>("Port")
                        .HasColumnType("INTEGER")
                        .HasColumnName("port");

                    b.Property<int?>("ProcessId")
                        .HasColumnType("INTEGER")
                        .HasColumnName("process_id");

                    b.Property<string>("Status")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("status");

                    b.Property<long>("UpdatedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("updated_at_utc");

                    b.Property<string>("WorkloadId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_id");

                    b.HasKey("InstanceId");

                    b.HasIndex("NodeId");

                    b.HasIndex("WorkloadId", "Status");

                    b.ToTable("deployment_instances", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.PlacementDecision", b =>
                {
                    b.Property<string>("DecisionId")
                        .HasColumnType("TEXT")
                        .HasColumnName("decision_id");

                    b.Property<long>("DecidedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("decided_at_utc");

                    b.Property<string>("EvaluationsJson")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("evaluations_json");

                    b.Property<string>("SelectedNodeId")
                        .HasColumnType("TEXT")
                        .HasColumnName("selected_node_id");

                    b.Property<string>("StrategyName")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("strategy_name");

                    b.Property<bool>("Succeeded")
                        .HasColumnType("INTEGER")
                        .HasColumnName("succeeded");

                    b.Property<string>("Summary")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("summary");

                    b.Property<string>("WorkloadId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_id");

                    b.HasKey("DecisionId");

                    b.HasIndex("WorkloadId", "DecidedAtUtc")
                        .IsDescending(false, true);

                    b.ToTable("placement_decisions", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.ResourceLease", b =>
                {
                    b.Property<string>("LeaseId")
                        .HasColumnType("TEXT")
                        .HasColumnName("lease_id");

                    b.Property<bool>("ExclusiveGpu")
                        .HasColumnType("INTEGER")
                        .HasColumnName("exclusive_gpu");

                    b.Property<long>("ExpiresAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("expires_at_utc");

                    b.Property<string>("InstanceId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("instance_id");

                    b.Property<bool>("IsActive")
                        .HasColumnType("INTEGER")
                        .HasColumnName("is_active");

                    b.Property<string>("NodeId")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("node_id");

                    b.Property<int>("ReservedCpuCores")
                        .HasColumnType("INTEGER")
                        .HasColumnName("reserved_cpu_cores");

                    b.Property<long>("ReservedRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("reserved_ram_mb");

                    b.HasKey("LeaseId");

                    b.HasIndex("InstanceId")
                        .IsUnique();

                    b.HasIndex("NodeId", "IsActive", "ExpiresAtUtc");

                    b.ToTable("resource_leases", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.WorkloadSpec", b =>
                {
                    b.Property<string>("WorkloadId")
                        .HasColumnType("TEXT")
                        .HasColumnName("workload_id");

                    b.Property<string>("Arguments")
                        .HasColumnType("TEXT")
                        .HasColumnName("arguments");

                    b.Property<string>("Artifact")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("artifact");

                    b.Property<long>("CreatedAtUtc")
                        .HasColumnType("INTEGER")
                        .HasColumnName("created_at_utc");

                    b.Property<bool>("ExclusiveGpu")
                        .HasColumnType("INTEGER")
                        .HasColumnName("exclusive_gpu");

                    b.Property<string>("HealthPath")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("health_path");

                    b.Property<int>("MinCpuCores")
                        .HasColumnType("INTEGER")
                        .HasColumnName("min_cpu_cores");

                    b.Property<long>("MinRamMb")
                        .HasColumnType("INTEGER")
                        .HasColumnName("min_ram_mb");

                    b.Property<string>("Name")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("name");

                    b.Property<bool>("PreferLowLoad")
                        .HasColumnType("INTEGER")
                        .HasColumnName("prefer_low_load");

                    b.Property<bool>("PreferLowRtt")
                        .HasColumnType("INTEGER")
                        .HasColumnName("prefer_low_rtt");

                    b.Property<int>("Replicas")
                        .HasColumnType("INTEGER")
                        .HasColumnName("replicas");

                    b.Property<string>("RequiredCapabilitiesJson")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("required_capabilities_json");

                    b.Property<string>("Runtime")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("runtime");

                    b.Property<string>("SchedulingStrategy")
                        .IsRequired()
                        .HasColumnType("TEXT")
                        .HasColumnName("scheduling_strategy");

                    b.HasKey("WorkloadId");

                    b.HasIndex("Name")
                        .IsUnique();

                    b.ToTable("workload_specs", (string)null);
                });

            modelBuilder.Entity("Orbit.Domain.Experiments.ExperimentRun", b =>
                {
                    b.HasOne("Orbit.Domain.Workloads.WorkloadSpec", null)
                        .WithMany()
                        .HasForeignKey("WorkloadId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Experiments.ExperimentSample", b =>
                {
                    b.HasOne("Orbit.Domain.Experiments.ExperimentRun", null)
                        .WithMany()
                        .HasForeignKey("ExperimentId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeCapability", b =>
                {
                    b.HasOne("Orbit.Domain.Nodes.WorkerNode", null)
                        .WithMany("Capabilities")
                        .HasForeignKey("NodeId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeEvent", b =>
                {
                    b.HasOne("Orbit.Domain.Nodes.WorkerNode", null)
                        .WithMany()
                        .HasForeignKey("NodeId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.NodeTelemetrySnapshot", b =>
                {
                    b.HasOne("Orbit.Domain.Nodes.WorkerNode", null)
                        .WithMany()
                        .HasForeignKey("NodeId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Routing.WorkloadRoutingPolicy", b =>
                {
                    b.HasOne("Orbit.Domain.Workloads.WorkloadSpec", null)
                        .WithMany()
                        .HasForeignKey("WorkloadId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.DeploymentInstance", b =>
                {
                    b.HasOne("Orbit.Domain.Nodes.WorkerNode", null)
                        .WithMany()
                        .HasForeignKey("NodeId")
                        .OnDelete(DeleteBehavior.Restrict)
                        .IsRequired();

                    b.HasOne("Orbit.Domain.Workloads.WorkloadSpec", null)
                        .WithMany()
                        .HasForeignKey("WorkloadId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.PlacementDecision", b =>
                {
                    b.HasOne("Orbit.Domain.Workloads.WorkloadSpec", null)
                        .WithMany()
                        .HasForeignKey("WorkloadId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.ResourceLease", b =>
                {
                    b.HasOne("Orbit.Domain.Workloads.DeploymentInstance", null)
                        .WithOne("Lease")
                        .HasForeignKey("Orbit.Domain.Workloads.ResourceLease", "InstanceId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();

                    b.HasOne("Orbit.Domain.Nodes.WorkerNode", null)
                        .WithMany()
                        .HasForeignKey("NodeId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .IsRequired();
                });

            modelBuilder.Entity("Orbit.Domain.Nodes.WorkerNode", b =>
                {
                    b.Navigation("Capabilities");
                });

            modelBuilder.Entity("Orbit.Domain.Workloads.DeploymentInstance", b =>
                {
                    b.Navigation("Lease");
                });
#pragma warning restore 612, 618
        }
    }
}
