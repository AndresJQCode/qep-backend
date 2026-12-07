using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPickingEquipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "equipment_type_seeds",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seeded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_type_seeds", x => x.tenant_id);
                });

            migrationBuilder.CreateTable(
                name: "equipment_types",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    is_seed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_types", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "equipment",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    max_weight_kg = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    max_volume_l = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    length_cm = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    width_cm = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    height_cm = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    compartments = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    base_x_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: true),
                    base_z_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: true),
                    base_rotation_deg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    picking_modes = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    restrictions = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment", x => x.id);
                    table.CheckConstraint("CK_equipment_base_position", "(base_x_m IS NULL AND base_z_m IS NULL AND base_rotation_deg IS NULL) OR (base_x_m IS NOT NULL AND base_z_m IS NOT NULL AND base_rotation_deg IS NOT NULL AND base_x_m >= 0 AND base_z_m >= 0 AND base_rotation_deg >= 0 AND base_rotation_deg < 360)");
                    table.CheckConstraint("CK_equipment_capacity", "(max_weight_kg IS NULL OR max_weight_kg > 0) AND (max_volume_l IS NULL OR max_volume_l > 0)");
                    table.CheckConstraint("CK_equipment_compartments", "compartments IS NULL OR compartments >= 1");
                    table.CheckConstraint("CK_equipment_picking_modes", "picking_modes <@ ARRAY['SingleOrder','BatchSortAfter','BatchSortOnCart']::text[]");
                    table.CheckConstraint("CK_equipment_quantity", "quantity >= 1");
                    table.CheckConstraint("CK_equipment_restrictions", "restrictions <@ ARRAY['NoRackAisles','RequiresCertifiedOperator','FloorLevelOnly','NoFragile']::text[]");
                    table.CheckConstraint("CK_equipment_size", "(length_cm IS NULL OR length_cm > 0) AND (width_cm IS NULL OR width_cm > 0) AND (height_cm IS NULL OR height_cm > 0)");
                    table.CheckConstraint("CK_equipment_status", "status IN ('Active','Maintenance','Retired')");
                    table.ForeignKey(
                        name: "FK_equipment_type",
                        column: x => x.type_id,
                        principalSchema: "wms",
                        principalTable: "equipment_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_equipment_type",
                schema: "wms",
                table: "equipment",
                column: "type_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_warehouse_code",
                schema: "wms",
                table: "equipment",
                columns: new[] { "warehouse_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_equipment_types_tenant",
                schema: "wms",
                table: "equipment_types",
                column: "tenant_id");

            // A mano (el snapshot no los conoce, igual que en el plano y en los turnos). La FK a bodega: la clave de Warehouse es un
            // WarehouseId y el dominio guarda Guid, así que EF no la cruza. RESTRICT: una bodega con equipos no se borra. Aditiva: sólo
            // crea sobre tablas nuevas.
            migrationBuilder.AddForeignKey(
                name: "FK_equipment_warehouse",
                schema: "wms",
                table: "equipment",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // El nombre del tipo es único por tenant sin distinguir mayúsculas (S-4); EF no expresa lower(name).
            migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_equipment_types_name\" ON wms.equipment_types (tenant_id, lower(name));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sólo corre en un rollback manual, nunca en un despliegue.
            migrationBuilder.Sql("DROP INDEX IF EXISTS wms.\"IX_equipment_types_name\";");

            migrationBuilder.DropTable(
                name: "equipment",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "equipment_type_seeds",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "equipment_types",
                schema: "wms");
        }
    }
}
