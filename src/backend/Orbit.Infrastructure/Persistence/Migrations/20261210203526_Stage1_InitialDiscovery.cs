using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Stage1_InitialDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "worker_nodes",
                columns: table => new
                {
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    display_name = table.Column<string>(type: "TEXT", nullable: false),
                    hostname = table.Column<string>(type: "TEXT", nullable: false),
                    region = table.Column<string>(type: "TEXT", nullable: false),
                    total_cpu_cores = table.Column<int>(type: "INTEGER", nullable: false),
                    total_ram_mb = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    last_seen_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    last_rtt_ms = table.Column<double>(type: "REAL", nullable: true),
                    latest_cpu_percent = table.Column<double>(type: "REAL", nullable: true),
                    latest_used_ram_mb = table.Column<long>(type: "INTEGER", nullable: true),
                    registered_at_utc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_worker_nodes", x => x.node_id);
                });

            migrationBuilder.CreateTable(
                name: "node_capabilities",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: false),
                    is_simulated = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_capabilities", x => x.id);
                    table.ForeignKey(
                        name: "FK_node_capabilities_worker_nodes_node_id",
                        column: x => x.node_id,
                        principalTable: "worker_nodes",
                        principalColumn: "node_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    event_type = table.Column<string>(type: "TEXT", nullable: false),
                    message = table.Column<string>(type: "TEXT", nullable: false),
                    occurred_at_utc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_node_events_worker_nodes_node_id",
                        column: x => x.node_id,
                        principalTable: "worker_nodes",
                        principalColumn: "node_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_telemetry_snapshots",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    captured_at_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    cpu_usage_percent = table.Column<double>(type: "REAL", nullable: false),
                    used_ram_mb = table.Column<long>(type: "INTEGER", nullable: false),
                    available_ram_mb = table.Column<long>(type: "INTEGER", nullable: false),
                    rtt_ms = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_telemetry_snapshots", x => x.id);
                    table.ForeignKey(
                        name: "FK_node_telemetry_snapshots_worker_nodes_node_id",
                        column: x => x.node_id,
                        principalTable: "worker_nodes",
                        principalColumn: "node_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_node_capabilities_node_id_key",
                table: "node_capabilities",
                columns: new[] { "node_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_node_events_node_id",
                table: "node_events",
                column: "node_id");

            migrationBuilder.CreateIndex(
                name: "IX_node_events_occurred_at_utc",
                table: "node_events",
                column: "occurred_at_utc",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_node_telemetry_snapshots_node_id_captured_at_utc",
                table: "node_telemetry_snapshots",
                columns: new[] { "node_id", "captured_at_utc" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "node_capabilities");

            migrationBuilder.DropTable(
                name: "node_events");

            migrationBuilder.DropTable(
                name: "node_telemetry_snapshots");

            migrationBuilder.DropTable(
                name: "worker_nodes");
        }
    }
}
