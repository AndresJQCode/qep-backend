using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Hr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositionReportsTo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "reports_to_id",
                schema: "hr",
                table: "positions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_positions_reports_to_id",
                schema: "hr",
                table: "positions",
                column: "reports_to_id");

            migrationBuilder.AddForeignKey(
                name: "FK_positions_positions_reports_to_id",
                schema: "hr",
                table: "positions",
                column: "reports_to_id",
                principalSchema: "hr",
                principalTable: "positions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_positions_positions_reports_to_id",
                schema: "hr",
                table: "positions");

            migrationBuilder.DropIndex(
                name: "IX_positions_reports_to_id",
                schema: "hr",
                table: "positions");

            migrationBuilder.DropColumn(
                name: "reports_to_id",
                schema: "hr",
                table: "positions");
        }
    }
}
