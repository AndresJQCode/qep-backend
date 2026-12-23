using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "activity_count",
                schema: "projects",
                table: "project_stories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "description",
                schema: "projects",
                table: "project_stories",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "due_date",
                schema: "projects",
                table: "project_stories",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_story_activities",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_member_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_column = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_column = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    from_member_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_member_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_story_activities", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_story_activities_project_stories_story_id",
                        column: x => x.story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "project_story_criteria",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    done = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_story_criteria", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_story_criteria_project_stories_story_id",
                        column: x => x.story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_story_activities_story_ordinal",
                schema: "projects",
                table: "project_story_activities",
                columns: new[] { "story_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_story_activities_tenant_story",
                schema: "projects",
                table: "project_story_activities",
                columns: new[] { "tenant_id", "story_id" });

            migrationBuilder.CreateIndex(
                name: "IX_project_story_criteria_story",
                schema: "projects",
                table: "project_story_criteria",
                column: "story_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_story_activities",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "project_story_criteria",
                schema: "projects");

            migrationBuilder.DropColumn(
                name: "activity_count",
                schema: "projects",
                table: "project_stories");

            migrationBuilder.DropColumn(
                name: "description",
                schema: "projects",
                table: "project_stories");

            migrationBuilder.DropColumn(
                name: "due_date",
                schema: "projects",
                table: "project_stories");
        }
    }
}
