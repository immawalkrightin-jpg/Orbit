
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
    [Migration("20261210203526_Stage1_InitialDiscovery")]
    partial class Stage1_InitialDiscovery
    {
        protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
#pragma warning disable 612, 618
            modelBuilder.HasAnnotation("ProductVersion", "8.0.34");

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

            modelBuilder.Entity("Orbit.Domain.Nodes.WorkerNode", b =>
                {
                    b.Navigation("Capabilities");
                });
#pragma warning restore 612, 618
        }
    }
}
