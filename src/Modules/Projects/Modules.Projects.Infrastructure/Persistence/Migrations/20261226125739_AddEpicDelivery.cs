using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEpicDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "delivery_accepted_by_name",
                schema: "projects",
                table: "project_epics",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "delivery_accepted_on",
                schema: "projects",
                table: "project_epics",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "delivery_note",
                schema: "projects",
                table: "project_epics",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivery_recorded_at",
                schema: "projects",
                table: "project_epics",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "delivery_recorded_by_member_id",
                schema: "projects",
                table: "project_epics",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "delivery_accepted_by_name",
                schema: "projects",
                table: "project_epics");

            migrationBuilder.DropColumn(
                name: "delivery_accepted_on",
                schema: "projects",
                table: "project_epics");

            migrationBuilder.DropColumn(
                name: "delivery_note",
                schema: "projects",
                table: "project_epics");

            migrationBuilder.DropColumn(
                name: "delivery_recorded_at",
                schema: "projects",
                table: "project_epics");

            migrationBuilder.DropColumn(
                name: "delivery_recorded_by_member_id",
                schema: "projects",
                table: "project_epics");
        }
    }
}
