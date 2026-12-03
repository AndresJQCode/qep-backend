using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryEventStops : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "inventory_event_stops",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    error_type = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_by_member_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolution_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_event_stops", x => x.id);
                    table.CheckConstraint("CK_inventory_event_stops_status", "status IN ('Stopped','Retried','Discarded')");
                    table.CheckConstraint("CK_inventory_event_stops_type", "document_type IN ('PurchaseOrder','Order','PosSale')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_event_stops_message",
                schema: "wms",
                table: "inventory_event_stops",
                column: "message_id");

            migrationBuilder.CreateIndex(
                name: "IX_inventory_event_stops_tenant_status_stopped",
                schema: "wms",
                table: "inventory_event_stops",
                columns: new[] { "tenant_id", "status", "stopped_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "UX_inventory_event_stops_message_stopped",
                schema: "wms",
                table: "inventory_event_stops",
                column: "message_id",
                unique: true,
                filter: "status = 'Stopped'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_event_stops",
                schema: "wms");
        }
    }
}
