using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboundOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "outbound_orders",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    customer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    carrier_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_version = table.Column<long>(type: "bigint", nullable: false),
                    source_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_via = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    released_by = table.Column<Guid>(type: "uuid", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbound_orders", x => x.id);
                    table.CheckConstraint("CK_outbound_orders_released_via", "released_via IN ('Supervisor','Rule')");
                    table.CheckConstraint("CK_outbound_orders_source", "source IN ('Manual','Shopify','Store','Quotation','Wholesale')");
                    table.CheckConstraint("CK_outbound_orders_status", "status IN ('Pending','Allocated','Short','Cancelled')");
                });

            migrationBuilder.CreateTable(
                name: "outbound_rules",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    release_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    allocation_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbound_rules", x => new { x.tenant_id, x.source });
                    table.CheckConstraint("CK_outbound_rules_allocation_mode", "allocation_mode IN ('Rules','Supervisor')");
                    table.CheckConstraint("CK_outbound_rules_release_mode", "release_mode IN ('Manual','Auto')");
                    table.CheckConstraint("CK_outbound_rules_source", "source IN ('Manual','Shopify','Store','Quotation','Wholesale')");
                });

            migrationBuilder.CreateTable(
                name: "outbound_order_lines",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    outbound_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_requested = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    quantity_allocated = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    quantity_awaiting = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    line_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbound_order_lines", x => x.id);
                    table.CheckConstraint("CK_outbound_order_lines_quantities", "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0");
                    table.CheckConstraint("CK_outbound_order_lines_status", "line_status IN ('Pending','Allocated','Awaiting','Short','Cancelled')");
                    table.ForeignKey(
                        name: "FK_outbound_order_lines_order",
                        column: x => x.outbound_order_id,
                        principalSchema: "wms",
                        principalTable: "outbound_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Las FKs hacia warehouses y owners se crean a mano: el dominio guarda Guid y EF no las cruza con los ids de Warehousing.
            // order_id (el pedido de Quotations) no lleva FK: es otro módulo.
            migrationBuilder.Sql(
                """
                ALTER TABLE wms.outbound_orders
                    ADD CONSTRAINT "FK_outbound_orders_warehouse" FOREIGN KEY (warehouse_id) REFERENCES wms.warehouses (id) ON DELETE RESTRICT,
                    ADD CONSTRAINT "FK_outbound_orders_owner" FOREIGN KEY (owner_id) REFERENCES wms.owners (id) ON DELETE RESTRICT;
                ALTER TABLE wms.outbound_rules
                    ADD CONSTRAINT "FK_outbound_rules_warehouse" FOREIGN KEY (warehouse_id) REFERENCES wms.warehouses (id) ON DELETE RESTRICT;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_outbound_order_lines_order_line",
                schema: "wms",
                table: "outbound_order_lines",
                columns: new[] { "outbound_order_id", "order_line_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbound_order_lines_variant",
                schema: "wms",
                table: "outbound_order_lines",
                column: "variant_id");

            migrationBuilder.CreateIndex(
                name: "IX_outbound_orders_active_order",
                schema: "wms",
                table: "outbound_orders",
                columns: new[] { "tenant_id", "order_id" },
                unique: true,
                filter: "status <> 'Cancelled'");

            migrationBuilder.CreateIndex(
                name: "IX_outbound_orders_warehouse_status",
                schema: "wms",
                table: "outbound_orders",
                columns: new[] { "tenant_id", "warehouse_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbound_order_lines",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "outbound_rules",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "outbound_orders",
                schema: "wms");
        }
    }
}
