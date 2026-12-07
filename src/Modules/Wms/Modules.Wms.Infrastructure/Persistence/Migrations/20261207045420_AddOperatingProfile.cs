using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatingProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_bulky",
                schema: "wms",
                table: "variant_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_fragile",
                schema: "wms",
                table: "variant_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "special_handling",
                schema: "wms",
                table: "variant_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "operating_profile_versions",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    schema_version = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                    profile = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    activated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    superseded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operating_profile_versions", x => x.id);
                    table.CheckConstraint("CK_operating_profile_versions_number", "number >= 1");
                    table.CheckConstraint("CK_operating_profile_versions_profile", "jsonb_typeof(profile) = 'object'");
                    table.CheckConstraint("CK_operating_profile_versions_stamps", "(status = 'Saved' AND activated_at IS NULL AND activated_by IS NULL AND superseded_at IS NULL AND superseded_by IS NULL) OR (status = 'Active' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NULL AND superseded_by IS NULL) OR (status = 'Superseded' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NOT NULL AND superseded_by IS NOT NULL)");
                    table.CheckConstraint("CK_operating_profile_versions_status", "status IN ('Saved','Active','Superseded')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_operating_profile_versions_active",
                schema: "wms",
                table: "operating_profile_versions",
                columns: new[] { "tenant_id", "warehouse_id" },
                unique: true,
                filter: "status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_operating_profile_versions_number",
                schema: "wms",
                table: "operating_profile_versions",
                columns: new[] { "tenant_id", "warehouse_id", "number" },
                unique: true);

            // Escrita a mano, fuera del snapshot: el dominio guarda Guid y la clave de Warehouse es un WarehouseId, así que EF no la
            // cruza (igual que FK_equipment_warehouse). RESTRICT: una bodega con versiones del perfil no se borra. Aditiva: sólo crea
            // sobre una tabla nueva. Lo que el perfil nombra (equipos, turnos, zonas, membresías) va dentro del jsonb, sin FK.
            migrationBuilder.AddForeignKey(
                name: "FK_operating_profile_versions_warehouse",
                schema: "wms",
                table: "operating_profile_versions",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_operating_profile_versions_warehouse",
                schema: "wms",
                table: "operating_profile_versions");

            migrationBuilder.DropTable(
                name: "operating_profile_versions",
                schema: "wms");

            migrationBuilder.DropColumn(
                name: "is_bulky",
                schema: "wms",
                table: "variant_profiles");

            migrationBuilder.DropColumn(
                name: "is_fragile",
                schema: "wms",
                table: "variant_profiles");

            migrationBuilder.DropColumn(
                name: "special_handling",
                schema: "wms",
                table: "variant_profiles");
        }
    }
}
