using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectChargeAdvance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "advance_applied",
                schema: "projects",
                table: "project_charges",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "advance_charge_id",
                schema: "projects",
                table: "project_charges",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "advance_applied",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "advance_charge_id",
                schema: "projects",
                table: "project_charges");
        }
    }
}
