using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIncidentRecountTask : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "recount_task_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_incidents_key",
                schema: "wms",
                table: "incidents",
                columns: new[] { "tenant_id", "location_id", "variant_id" },
                filter: "location_id IS NOT NULL AND variant_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_incidents_recount",
                schema: "wms",
                table: "incidents",
                columns: new[] { "tenant_id", "recount_task_id" },
                filter: "recount_task_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_incidents_key",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropIndex(
                name: "IX_incidents_recount",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "recount_task_id",
                schema: "wms",
                table: "incidents");
        }
    }
}
