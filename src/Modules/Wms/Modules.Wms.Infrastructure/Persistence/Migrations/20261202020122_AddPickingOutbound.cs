using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// T6c (spec 2026-11-29 §5.6 y §5.11, V-15): los estados <c>Picking</c> y <c>Picked</c> del pedido de salida,
    /// <c>outbound_order_lines.quantity_picked</c> (lo entregado en empaque) y el índice único parcial <c>IX_tasks_open_pick</c> (un solo
    /// <c>Pick</c> abierto por pedido). Aditiva: el <c>DEFAULT 0</c> cubre a los pods viejos, que no escriben la columna.
    /// </summary>
    public partial class AddPickingOutbound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_outbound_orders_status",
                schema: "wms",
                table: "outbound_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_picked",
                schema: "wms",
                table: "outbound_order_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_tasks_open_pick",
                schema: "wms",
                table: "tasks",
                columns: new[] { "tenant_id", "source_id" },
                unique: true,
                filter: "type = 'Pick' AND status NOT IN ('Done','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_orders_status",
                schema: "wms",
                table: "outbound_orders",
                sql: "status IN ('Pending','Allocated','Short','Cancelled','Picking','Picked')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines",
                sql: "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0 AND quantity_picked >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restricciones globales del plan T6: el Down no estrecha CK_outbound_orders_status (puede haber pedidos Picking o Picked);
            // quita el índice y la columna nueva, y devuelve el CHECK de cantidades a su forma sin ella.
            migrationBuilder.DropIndex(
                name: "IX_tasks_open_pick",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "quantity_picked",
                schema: "wms",
                table: "outbound_order_lines");

            migrationBuilder.AddCheckConstraint(
                name: "CK_outbound_order_lines_quantities",
                schema: "wms",
                table: "outbound_order_lines",
                sql: "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0");
        }
    }
}
