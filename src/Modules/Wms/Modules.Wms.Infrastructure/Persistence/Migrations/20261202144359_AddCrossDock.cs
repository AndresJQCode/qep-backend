using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrossDock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes");

            migrationBuilder.AddColumn<bool>(
                name: "cross_dock_enabled",
                schema: "wms",
                table: "warehouses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<short>(
                name: "cross_dock_max_wait_hours",
                schema: "wms",
                table: "warehouses",
                type: "smallint",
                nullable: false,
                defaultValue: (short)24);

            migrationBuilder.AddCheckConstraint(
                name: "CK_warehouses_cross_dock_max_wait_hours",
                schema: "wms",
                table: "warehouses",
                sql: "cross_dock_max_wait_hours BETWEEN 1 AND 168");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange','CrossDock')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes",
                sql: "task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange','CrossDock')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Spec T8 §8: el Down no estrecha los CHECK de tipos (un CrossDock ya escrito los violaría).
            migrationBuilder.DropCheckConstraint(
                name: "CK_warehouses_cross_dock_max_wait_hours",
                schema: "wms",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "cross_dock_enabled",
                schema: "wms",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "cross_dock_max_wait_hours",
                schema: "wms",
                table: "warehouses");
        }
    }
}
