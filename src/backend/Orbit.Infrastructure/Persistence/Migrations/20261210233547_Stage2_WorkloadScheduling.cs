using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Stage2_WorkloadScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "workload_specs",
                columns: table => new
                {
                    workload_id = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    runtime = table.Column<string>(type: "TEXT", nullable: false),
                    artifact = table.Column<string>(type: "TEXT", nullable: false),
                    arguments = table.Column<string>(type: "TEXT", nullable: true),
                    health_path = table.Column<string>(type: "TEXT", nullable: false),
                    replicas = table.Column<int>(type: "INTEGER", nullable: false),
                    min_cpu_cores = table.Column<int>(type: "INTEGER", nullable: false),
                    min_ram_mb = table.Column<long>(type: "INTEGER", nullable: false),
                    required_capabilities_json = table.Column<string>(type: "TEXT", nullable: false),
                    exclusive_gpu = table.Column<bool>(type: "INTEGER", nullable: false),
                    prefer_low_load = table.Column<bool>(type: "INTEGER", nullable: false),
                    prefer_low_rtt = table.Column<bool>(type: "INTEGER", nullable: false),
                    scheduling_strategy = table.Column<string>(type: "TEXT", nullable: false),
                    created_at_utc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workload_specs", x => x.workload_id);
                });

            migrationBuilder.CreateTable(
                name: "deployment_instances",
                columns: table => new
                {
                    instance_id = table.Column<string>(type: "TEXT", nullable: false),
                    workload_id = table.Column<string>(type: "TEXT", nullable: false),
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    host = table.Column<string>(type: "TEXT", nullable: true),
                    port = table.Column<int>(type: "INTEGER", nullable: true),
                    process_id = table.Column<int>(type: "INTEGER", nullable: true),
                    message = table.Column<string>(type: "TEXT", nullable: false),
                    created_at_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at_utc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deployment_instances", x => x.instance_id);
                    table.ForeignKey(
                        name: "FK_deployment_instances_worker_nodes_node_id",
                        column: x => x.node_id,
                        principalTable: "worker_nodes",
                        principalColumn: "node_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_deployment_instances_workload_specs_workload_id",
                        column: x => x.workload_id,
                        principalTable: "workload_specs",
                        principalColumn: "workload_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "placement_decisions",
                columns: table => new
                {
                    decision_id = table.Column<string>(type: "TEXT", nullable: false),
                    workload_id = table.Column<string>(type: "TEXT", nullable: false),
                    strategy_name = table.Column<string>(type: "TEXT", nullable: false),
                    selected_node_id = table.Column<string>(type: "TEXT", nullable: true),
                    succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    summary = table.Column<string>(type: "TEXT", nullable: false),
                    evaluations_json = table.Column<string>(type: "TEXT", nullable: false),
                    decided_at_utc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_placement_decisions", x => x.decision_id);
                    table.ForeignKey(
                        name: "FK_placement_decisions_workload_specs_workload_id",
                        column: x => x.workload_id,
                        principalTable: "workload_specs",
                        principalColumn: "workload_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "resource_leases",
                columns: table => new
                {
                    lease_id = table.Column<string>(type: "TEXT", nullable: false),
                    instance_id = table.Column<string>(type: "TEXT", nullable: false),
                    node_id = table.Column<string>(type: "TEXT", nullable: false),
                    reserved_cpu_cores = table.Column<int>(type: "INTEGER", nullable: false),
                    reserved_ram_mb = table.Column<long>(type: "INTEGER", nullable: false),
                    exclusive_gpu = table.Column<bool>(type: "INTEGER", nullable: false),
                    expires_at_utc = table.Column<long>(type: "INTEGER", nullable: false),
                    is_active = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resource_leases", x => x.lease_id);
                    table.ForeignKey(
                        name: "FK_resource_leases_deployment_instances_instance_id",
                        column: x => x.instance_id,
                        principalTable: "deployment_instances",
                        principalColumn: "instance_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_resource_leases_worker_nodes_node_id",
                        column: x => x.node_id,
                        principalTable: "worker_nodes",
                        principalColumn: "node_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_deployment_instances_node_id",
                table: "deployment_instances",
                column: "node_id");

            migrationBuilder.CreateIndex(
                name: "IX_deployment_instances_workload_id_status",
                table: "deployment_instances",
                columns: new[] { "workload_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_placement_decisions_workload_id_decided_at_utc",
                table: "placement_decisions",
                columns: new[] { "workload_id", "decided_at_utc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_resource_leases_instance_id",
                table: "resource_leases",
                column: "instance_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resource_leases_node_id_is_active_expires_at_utc",
                table: "resource_leases",
                columns: new[] { "node_id", "is_active", "expires_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_workload_specs_name",
                table: "workload_specs",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "placement_decisions");

            migrationBuilder.DropTable(
                name: "resource_leases");

            migrationBuilder.DropTable(
                name: "deployment_instances");

            migrationBuilder.DropTable(
                name: "workload_specs");
        }
    }
}
