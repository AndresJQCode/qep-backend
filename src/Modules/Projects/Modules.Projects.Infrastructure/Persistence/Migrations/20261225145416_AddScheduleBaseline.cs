using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "baseline_ends_on",
                schema: "projects",
                table: "projects",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "baseline_set_at",
                schema: "projects",
                table: "projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "baseline_set_by_member_id",
                schema: "projects",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "baseline_due_date",
                schema: "projects",
                table: "project_stories",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "baseline_start_date",
                schema: "projects",
                table: "project_stories",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "baseline_ends_on",
                schema: "projects",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "baseline_set_at",
                schema: "projects",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "baseline_set_by_member_id",
                schema: "projects",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "baseline_due_date",
                schema: "projects",
                table: "project_stories");

            migrationBuilder.DropColumn(
                name: "baseline_start_date",
                schema: "projects",
                table: "project_stories");
        }
    }
}
