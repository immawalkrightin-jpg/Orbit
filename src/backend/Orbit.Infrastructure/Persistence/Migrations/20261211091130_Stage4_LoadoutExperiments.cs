using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Stage4_LoadoutExperiments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "experiment_runs",
                columns: table => new
                {
                    experiment_id = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    workload_id = table.Column<string>(type: "TEXT", nullable: false),
                    workload_name = table.Column<string>(type: "TEXT", nullable: false),
                    scheduling_strategy = table.Column<string>(type: "TEXT", nullable: false),
                    routing_strategy = table.Column<string>(type: "TEXT", nullable: false),
                    target_rps = table.Column<int>(type: "INTEGER", nullable: false),
                    concurrency = table.Column<int>(type: "INTEGER", nullable: false),
                    duration_seconds = table.Column<int>(type: "INTEGER", nullable: false),
                    ramp_up_seconds = table.Column<int>(type: "INTEGER", nullable: false),
                    request_path = table.Column<string>(type: "TEXT", nullable: false),
                    inject_fault_at_second = table.Column<int>(type: "INTEGER", nullable: true),
                    fault_injected = table.Column<bool>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    message = table.Column<string>(type: "TEXT", nullable: false),
                    started_at_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    completed_at_utc = table.Column<long>(type: "INTEGER", nullable: true),
                    total_requests = table.Column<long>(type: "INTEGER", nullable: false),
                    succeeded_requests = table.Column<long>(type: "INTEGER", nullable: false),
                    failed_requests = table.Column<long>(type: "INTEGER", nullable: false),
                    error_rate_percent = table.Column<double>(type: "REAL", nullable: false),
                    achieved_rps = table.Column<double>(type: "REAL", nullable: false),
                    avg_latency_ms = table.Column<double>(type: "REAL", nullable: true),
                    p50_latency_ms = table.Column<double>(type: "REAL", nullable: true),
                    p95_latency_ms = table.Column<double>(type: "REAL", nullable: true),
                    p99_latency_ms = table.Column<double>(type: "REAL", nullable: true),
                    node_imbalance_std_dev = table.Column<double>(type: "REAL", nullable: true),
                    node_breakdown_json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_experiment_runs", x => x.experiment_id);
                    table.ForeignKey(
                        name: "FK_experiment_runs_workload_specs_workload_id",
                        column: x => x.workload_id,
                        principalTable: "workload_specs",
                        principalColumn: "workload_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "experiment_samples",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    experiment_id = table.Column<string>(type: "TEXT", nullable: false),
                    captured_at_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    node_id = table.Column<string>(type: "TEXT", nullable: true),
                    instance_id = table.Column<string>(type: "TEXT", nullable: true),
                    node_cpu_percent = table.Column<double>(type: "REAL", nullable: true),
                    node_used_ram_mb = table.Column<long>(type: "INTEGER", nullable: true),
                    node_rtt_ms = table.Column<double>(type: "REAL", nullable: true),
                    target_rps = table.Column<int>(type: "INTEGER", nullable: false),
                    concurrency = table.Column<int>(type: "INTEGER", nullable: false),
                    latency_ms = table.Column<double>(type: "REAL", nullable: false),
                    upstream_ms = table.Column<double>(type: "REAL", nullable: true),
                    http_status_code = table.Column<int>(type: "INTEGER", nullable: false),
                    retries = table.Column<int>(type: "INTEGER", nullable: false),
                    succeeded = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_experiment_samples", x => x.id);
                    table.ForeignKey(
                        name: "FK_experiment_samples_experiment_runs_experiment_id",
                        column: x => x.experiment_id,
                        principalTable: "experiment_runs",
                        principalColumn: "experiment_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_experiment_runs_started_at_utc",
                table: "experiment_runs",
                column: "started_at_utc",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_experiment_runs_workload_id_started_at_utc",
                table: "experiment_runs",
                columns: new[] { "workload_id", "started_at_utc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_experiment_samples_experiment_id_captured_at_utc",
                table: "experiment_samples",
                columns: new[] { "experiment_id", "captured_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "experiment_samples");

            migrationBuilder.DropTable(
                name: "experiment_runs");
        }
    }
}
