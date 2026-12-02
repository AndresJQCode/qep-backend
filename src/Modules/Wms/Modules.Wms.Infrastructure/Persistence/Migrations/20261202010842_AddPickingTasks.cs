using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// T6b (spec 2026-11-29 §8, V-15): el tipo <c>Pick</c>, el estado <c>NeedsRecovery</c>, la novedad <c>ShortPick</c> y
    /// <c>task_lines.quantity_taken</c> con su <c>CHECK</c>. Aditiva: el <c>DEFAULT 0</c> cubre a los pods viejos, que no escriben la columna.
    /// </summary>
    public partial class AddPickingTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_taken",
                schema: "wms",
                table: "task_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks",
                sql: "status IN ('Planned','Ready','Assigned','InProgress','Done','Cancelled','Blocked','NeedsRecovery')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish','Pick')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_lines_taken",
                schema: "wms",
                table: "task_lines",
                sql: "quantity_taken >= 0 AND quantity_taken <= quantity_planned AND (quantity_taken = 0 OR quantity_taken >= quantity_confirmed)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes",
                sql: "task_type IN ('Move','Count','Putaway','Replenish','Pick')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount','LocationFull','QtyMismatch','ShortPick')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restricciones globales del plan T6: el Down no estrecha CK_tasks_type, CK_tasks_status, CK_task_assignment_modes_type ni
            // CK_incidents_type (puede haber filas con Pick, NeedsRecovery o ShortPick); sólo quita la columna nueva y su CHECK.
            migrationBuilder.DropCheckConstraint(
                name: "CK_task_lines_taken",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropColumn(
                name: "quantity_taken",
                schema: "wms",
                table: "task_lines");
        }
    }
}
