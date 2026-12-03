using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHandlingUnitsAndPacking : Migration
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

            migrationBuilder.DropCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddColumn<Guid>(
                name: "handling_unit_id",
                schema: "wms",
                table: "reservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "packed_at",
                schema: "wms",
                table: "outbound_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "packed_by",
                schema: "wms",
                table: "outbound_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_packed",
                schema: "wms",
                table: "outbound_order_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "handling_units",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    current_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_handling_units", x => x.id);
                    table.CheckConstraint("CK_handling_units_closed", "status <> 'Closed' OR closed_at IS NOT NULL");
                    table.CheckConstraint("CK_handling_units_kind", "kind IN ('Box')");
                    table.CheckConstraint("CK_handling_units_status", "status IN ('Building','Active','Closed')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_tasks_open_pack",
                schema: "wms",
                table: "tasks",
                columns: new[] { "tenant_id", "source_id" },
                unique: true,
                filter: "type = 'Pack' AND status NOT IN ('Done','Cancelled')");

            // Spec T7 §5.3: un dueño, una bodega y una ubicación por placa. A mano, como las de outbound_orders: el agregado guarda Guid.
            migrationBuilder.Sql(
                """
                ALTER TABLE wms.handling_units
                    ADD CONSTRAINT "FK_handling_units_warehouse" FOREIGN KEY (warehouse_id) REFERENCES wms.warehouses (id) ON DELETE RESTRICT,
                    ADD CONSTRAINT "FK_handling_units_owner" FOREIGN KEY (owner_id) REFERENCES wms.owners (id) ON DELETE RESTRICT,
                    ADD CONSTRAINT "FK_handling_units_location" FOREIGN KEY (current_location_id) REFERENCES wms.locations (id) ON DELETE RESTRICT;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish','Pick','Pack')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_task_assignment_modes_type",
                schema: "wms",
                table: "task_assignment_modes",
                sql: "task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack')");

            migrationBuilder.CreateIndex(
                name: "IX_stock_balances_handling_unit_id",
                schema: "wms",
                table: "stock_balances",
                column: "handling_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_reservations_handling_unit_id",
                schema: "wms",
                table: "reservations",
                column: "handling_unit_id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_orders_status",
                schema: "wms",
                table: "outbound_orders",
                sql: "status IN ('Pending','Allocated','Short','Cancelled','Picking','Picked','Packed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines",
                sql: "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0 AND quantity_picked >= 0 AND quantity_packed >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount','LocationFull','QtyMismatch','ShortPick','PackShort','PackOver','OrderChanged')");

            migrationBuilder.CreateIndex(
                name: "IX_handling_units_location",
                schema: "wms",
                table: "handling_units",
                columns: new[] { "tenant_id", "current_location_id" },
                filter: "status <> 'Closed'");

            migrationBuilder.CreateIndex(
                name: "IX_handling_units_source",
                schema: "wms",
                table: "handling_units",
                columns: new[] { "tenant_id", "source_type", "source_id" });

            migrationBuilder.CreateIndex(
                name: "IX_handling_units_tenant_code",
                schema: "wms",
                table: "handling_units",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_reservations_handling_unit",
                schema: "wms",
                table: "reservations",
                column: "handling_unit_id",
                principalSchema: "wms",
                principalTable: "handling_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_stock_balances_handling_unit",
                schema: "wms",
                table: "stock_balances",
                column: "handling_unit_id",
                principalSchema: "wms",
                principalTable: "handling_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Spec T7 §8: el Down no estrecha los CHECK (puede haber tareas Pack, pedidos Packed o novedades de empaque). La tabla de placas
            // sólo se borra si ningún movimiento inmutable la nombra (precedente: el Down vacío de AddInventoryLedger); antes de revertir se
            // despacha o devuelve todo lo que esté en placas.
            migrationBuilder.DropForeignKey(
                name: "FK_reservations_handling_unit",
                schema: "wms",
                table: "reservations");

            migrationBuilder.DropForeignKey(
                name: "FK_stock_balances_handling_unit",
                schema: "wms",
                table: "stock_balances");

            migrationBuilder.DropIndex(
                name: "IX_tasks_open_pack",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "IX_stock_balances_handling_unit_id",
                schema: "wms",
                table: "stock_balances");

            migrationBuilder.DropIndex(
                name: "IX_reservations_handling_unit_id",
                schema: "wms",
                table: "reservations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "handling_unit_id",
                schema: "wms",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "packed_at",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "packed_by",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropColumn(
                name: "quantity_packed",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines",
                sql: "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0 AND quantity_picked >= 0");

            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM wms.stock_movements
                        WHERE from_handling_unit_id IS NOT NULL OR to_handling_unit_id IS NOT NULL) THEN
                        DROP TABLE wms.handling_units;
                    END IF;
                END $$;
                """);
        }
    }
}
