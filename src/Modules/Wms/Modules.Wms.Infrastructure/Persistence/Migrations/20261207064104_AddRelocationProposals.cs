using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRelocationProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "relocation_proposals",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    objective = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    max_moves = table.Column<int>(type: "integer", nullable: false),
                    rules = table.Column<string>(type: "jsonb", nullable: false),
                    based_on_profile_version = table.Column<int>(type: "integer", nullable: false),
                    layout_version = table.Column<long>(type: "bigint", nullable: false),
                    window_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_days = table.Column<int>(type: "integer", nullable: false),
                    travel_origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    before = table.Column<string>(type: "jsonb", nullable: false),
                    after = table.Column<string>(type: "jsonb", nullable: false),
                    valid_count = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relocation_proposals", x => x.id);
                    table.CheckConstraint("CK_relocation_proposals_max_moves", "max_moves BETWEEN 1 AND 200");
                    table.CheckConstraint("CK_relocation_proposals_objective", "objective IN ('LessTravel','Ergonomics','Balance')");
                    table.CheckConstraint("CK_relocation_proposals_origin", "origin IN ('Rules')");
                    table.CheckConstraint("CK_relocation_proposals_resolved", "(status = 'Draft' AND resolved_at IS NULL AND resolved_by IS NULL) OR (status IN ('Approved','Discarded') AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL) OR (status = 'Stale' AND resolved_at IS NOT NULL AND resolved_by IS NULL)");
                    table.CheckConstraint("CK_relocation_proposals_scope", "scope IN ('ClassA','ClassAB','All')");
                    table.CheckConstraint("CK_relocation_proposals_status", "status IN ('Draft','Approved','Discarded','Stale')");
                });

            migrationBuilder.CreateTable(
                name: "relocation_moves",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    handling_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    abc_class = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    pick_lines = table.Column<int>(type: "integer", nullable: false),
                    units = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    valid = table.Column<bool>(type: "boolean", nullable: false),
                    rejection = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    saved_meters_per_day = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relocation_moves", x => x.id);
                    table.CheckConstraint("CK_relocation_moves_rejection", "valid = (rejection IS NULL)");
                    table.ForeignKey(
                        name: "FK_relocation_moves_proposal",
                        column: x => x.proposal_id,
                        principalSchema: "wms",
                        principalTable: "relocation_proposals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_relocation_moves_ordinal",
                schema: "wms",
                table: "relocation_moves",
                columns: new[] { "proposal_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_relocation_proposals_warehouse",
                schema: "wms",
                table: "relocation_proposals",
                columns: new[] { "tenant_id", "warehouse_id", "created_at" },
                descending: new[] { false, false, true });

            // Escrita a mano, fuera del snapshot: el dominio guarda Guid y la clave de Warehouse es un WarehouseId, así que EF no la
            // cruza (igual que FK_operating_profile_versions_warehouse). RESTRICT: una bodega con propuestas no se borra. Aditiva:
            // sólo crea sobre una tabla nueva.
            migrationBuilder.AddForeignKey(
                name: "FK_relocation_proposals_warehouse",
                schema: "wms",
                table: "relocation_proposals",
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
                name: "FK_relocation_proposals_warehouse",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.DropTable(
                name: "relocation_moves",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "relocation_proposals",
                schema: "wms");
        }
    }
}
