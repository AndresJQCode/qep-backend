using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStagingAndDispatch : Migration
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
                name: "CK_outbound_orders_status",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.AlterColumn<Guid>(
                name: "variant_id",
                schema: "wms",
                table: "task_lines",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "handling_unit_id",
                schema: "wms",
                table: "task_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "partial_dispatch_enabled",
                schema: "wms",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "partial",
                schema: "wms",
                table: "outbound_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "shipped_at",
                schema: "wms",
                table: "outbound_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "shipped_by",
                schema: "wms",
                table: "outbound_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tracking_number",
                schema: "wms",
                table: "outbound_orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_waived",
                schema: "wms",
                table: "outbound_order_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_tasks_open_stage",
                schema: "wms",
                table: "tasks",
                columns: new[] { "tenant_id", "source_id" },
                unique: true,
                filter: "type = 'Stage' AND status NOT IN ('Done','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage')");

            migrationBuilder.CreateIndex(
                name: "IX_task_lines_handling_unit_id",
                schema: "wms",
                table: "task_lines",
                column: "handling_unit_id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_lines_subject",
                schema: "wms",
                table: "task_lines",
                sql: "variant_id IS NOT NULL OR handling_unit_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes",
                sql: "task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_orders_status",
                schema: "wms",
                table: "outbound_orders",
                sql: "status IN ('Pending','Allocated','Short','Cancelled','Picking','Picked','Packed','Staged','Shipped')");

            migrationBuilder.AddForeignKey(
                name: "FK_task_lines_handling_unit",
                schema: "wms",
                table: "task_lines",
                column: "handling_unit_id",
                principalSchema: "wms",
                principalTable: "handling_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Spec T7 §8: el Down no estrecha los CHECK (un pedido Staged/Shipped o un Stage ya escrito los violaría) y variant_id sigue nulo
            // (una línea de Stage no tiene variante). Antes de revertir se despacha o devuelve lo que esté en placas.
            migrationBuilder.DropForeignKey(
                name: "FK_task_lines_handling_unit",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropIndex(
                name: "IX_tasks_open_stage",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "IX_task_lines_handling_unit_id",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_task_lines_subject",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropColumn(
                name: "handling_unit_id",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropColumn(
                name: "partial_dispatch_enabled",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "partial",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "shipped_at",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "shipped_by",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "tracking_number",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "quantity_waived",
                schema: "wms",
                table: "outbound_order_lines");
        }
    }
}
