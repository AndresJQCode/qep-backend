using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAutoAssignment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "offer_expires_at",
                schema: "wms",
                table: "tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "assignment_wakeups",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_assignment_wakeups", x => new { x.tenant_id, x.warehouse_id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_tasks_offer_expires",
                schema: "wms",
                table: "tasks",
                column: "offer_expires_at",
                filter: "offer_expires_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assignment_wakeups",
                schema: "wms");

            migrationBuilder.DropIndex(
                name: "IX_tasks_offer_expires",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "offer_expires_at",
                schema: "wms",
                table: "tasks");
        }
    }
}
