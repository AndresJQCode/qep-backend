using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboundTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "reservation_id",
                schema: "wms",
                table: "task_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_task_lines_reservation_id",
                schema: "wms",
                table: "task_lines",
                column: "reservation_id");

            migrationBuilder.AddForeignKey(
                name: "FK_task_lines_reservation",
                schema: "wms",
                table: "task_lines",
                column: "reservation_id",
                principalSchema: "wms",
                principalTable: "reservations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_task_lines_reservation",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropIndex(
                name: "IX_task_lines_reservation_id",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.DropColumn(
                name: "reservation_id",
                schema: "wms",
                table: "task_lines");
        }
    }
}
