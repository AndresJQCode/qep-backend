using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRfidCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rfid_counts",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rack_id = table.Column<Guid>(type: "uuid", nullable: false),
                    counted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    unknown_tags = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rfid_counts", x => x.id);
                    table.ForeignKey(
                        name: "FK_rfid_counts_rack",
                        column: x => x.rack_id,
                        principalSchema: "wms",
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_rfid_counts_warehouse",
                        column: x => x.warehouse_id,
                        principalSchema: "wms",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rfid_count_lines",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tags_read = table.Column<int>(type: "integer", nullable: false),
                    manual_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    expected_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    adjustment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rfid_count_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rfid_count_lines", x => x.id);
                    table.CheckConstraint("CK_rfid_count_lines_status", "status IN ('Matches','Differs','Untagged','Unexpected','SerialTracked')");
                    table.ForeignKey(
                        name: "FK_rfid_count_lines_count",
                        column: x => x.rfid_count_id,
                        principalSchema: "wms",
                        principalTable: "rfid_counts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rfid_tags_tenant_variant",
                schema: "wms",
                table: "rfid_tags",
                columns: new[] { "tenant_id", "variant_id" });

            migrationBuilder.CreateIndex(
                name: "IX_rfid_count_lines_adjustment",
                schema: "wms",
                table: "rfid_count_lines",
                column: "adjustment_id",
                filter: "adjustment_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_rfid_count_lines_count_variant",
                schema: "wms",
                table: "rfid_count_lines",
                columns: new[] { "rfid_count_id", "variant_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rfid_counts_rack",
                schema: "wms",
                table: "rfid_counts",
                column: "rack_id");

            migrationBuilder.CreateIndex(
                name: "IX_rfid_counts_tenant_occurred",
                schema: "wms",
                table: "rfid_counts",
                columns: new[] { "tenant_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "IX_rfid_counts_warehouse",
                schema: "wms",
                table: "rfid_counts",
                column: "warehouse_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rfid_count_lines",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "rfid_counts",
                schema: "wms");

            migrationBuilder.DropIndex(
                name: "IX_rfid_tags_tenant_variant",
                schema: "wms",
                table: "rfid_tags");
        }
    }
}
