using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Orbit.Domain.Nodes;

namespace Orbit.Infrastructure.Persistence;

public class OrbitDbContext(DbContextOptions<OrbitDbContext> options) : DbContext(options)
{
    public DbSet<WorkerNode> Nodes => Set<WorkerNode>();
    public DbSet<NodeCapability> Capabilities => Set<NodeCapability>();
    public DbSet<NodeTelemetrySnapshot> Telemetry => Set<NodeTelemetrySnapshot>();
    public DbSet<NodeEvent> Events => Set<NodeEvent>();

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
    }
}
