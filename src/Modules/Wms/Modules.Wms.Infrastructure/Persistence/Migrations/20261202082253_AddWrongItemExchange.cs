using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWrongItemExchange : Migration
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

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddColumn<Guid>(
                name: "follow_up_task_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes",
                sql: "task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange')");

            migrationBuilder.CreateIndex(
                name: "IX_incidents_follow_up",
                schema: "wms",
                table: "incidents",
                columns: new[] { "tenant_id", "follow_up_task_id" },
                filter: "follow_up_task_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents",
                sql: "resolution IS NULL OR resolution IN ('Accept','AcceptIntoStock','ReturnToSupplier','WriteOff','CompleteLot','Adjust')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount','LocationFull','QtyMismatch','ShortPick','PackShort','PackOver','OrderChanged','WrongItemPicked')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Spec T7 §8: el Down no estrecha los CHECK (una Exchange, un WrongItemPicked o un Adjust ya escritos los violarían).
            migrationBuilder.DropIndex(
                name: "IX_incidents_follow_up",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "follow_up_task_id",
                schema: "wms",
                table: "incidents");
        }
    }
}
