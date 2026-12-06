using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseLayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "warehouse_layouts",
                schema: "wms",
                columns: table => new
                {
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    length_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    height_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warehouse_layouts", x => x.warehouse_id);
                    table.CheckConstraint("CK_warehouse_layouts_dimensions", "width_m > 0 AND length_m > 0 AND height_m > 0");
                });

            migrationBuilder.CreateTable(
                name: "layout_elements",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    x_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    z_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    depth_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    height_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    rotation_deg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    levels = table.Column<int>(type: "integer", nullable: true),
                    positions = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_layout_elements", x => x.id);
                    table.CheckConstraint("CK_layout_elements_grid", "(levels IS NULL OR levels > 0) AND (positions IS NULL OR positions > 0)");
                    table.CheckConstraint("CK_layout_elements_kind", "kind IN ('Rack','Zone','Dock')");
                    table.CheckConstraint("CK_layout_elements_size", "width_m > 0 AND depth_m > 0 AND height_m > 0");
                    table.ForeignKey(
                        name: "FK_layout_elements_layout",
                        column: x => x.warehouse_id,
                        principalSchema: "wms",
                        principalTable: "warehouse_layouts",
                        principalColumn: "warehouse_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_layout_elements_location",
                schema: "wms",
                table: "layout_elements",
                column: "location_id",
                unique: true,
                filter: "location_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_layout_elements_warehouse",
                schema: "wms",
                table: "layout_elements",
                column: "warehouse_id");

            // Las FKs a bodega y ubicación van a mano (el agregado guarda Guid y EF no las cruza con los ids convertidos de Warehousing).
            // La de ubicación es SET NULL: borrar una ubicación no la frena el plano (spec 2026-12-06 §3). Aditiva: sólo crea.
            migrationBuilder.AddForeignKey(
                name: "FK_warehouse_layouts_warehouse",
                schema: "wms",
                table: "warehouse_layouts",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_layout_elements_location",
                schema: "wms",
                table: "layout_elements",
                column: "location_id",
                principalSchema: "wms",
                principalTable: "locations",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "layout_elements",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "warehouse_layouts",
                schema: "wms");
        }
    }
}
