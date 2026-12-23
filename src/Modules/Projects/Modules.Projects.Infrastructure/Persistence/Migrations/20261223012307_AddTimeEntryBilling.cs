using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTimeEntryBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "billable",
                schema: "projects",
                table: "project_time_entries",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "charge_id",
                schema: "projects",
                table: "project_time_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_time_entries_charge",
                schema: "projects",
                table: "project_time_entries",
                column: "charge_id",
                filter: "charge_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_project_time_entries_claim",
                schema: "projects",
                table: "project_time_entries",
                sql: "billable OR charge_id IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_project_time_entries_project_charges_charge_id",
                schema: "projects",
                table: "project_time_entries",
                column: "charge_id",
                principalSchema: "projects",
                principalTable: "project_charges",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_project_time_entries_project_charges_charge_id",
                schema: "projects",
                table: "project_time_entries");

            migrationBuilder.DropIndex(
                name: "IX_project_time_entries_charge",
                schema: "projects",
                table: "project_time_entries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_project_time_entries_claim",
                schema: "projects",
                table: "project_time_entries");

            migrationBuilder.DropColumn(
                name: "billable",
                schema: "projects",
                table: "project_time_entries");

            migrationBuilder.DropColumn(
                name: "charge_id",
                schema: "projects",
                table: "project_time_entries");
        }
    }
}
