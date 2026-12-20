using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTimeTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_story_timers",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_story_timers", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_story_timers_project_stories_story_id",
                        column: x => x.story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "project_time_entries",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_time_entries", x => x.id);
                    table.CheckConstraint("CK_project_time_entries_minutes", "minutes >= 1");
                    table.ForeignKey(
                        name: "FK_project_time_entries_project_stories_story_id",
                        column: x => x.story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_story_timers_story_id",
                schema: "projects",
                table: "project_story_timers",
                column: "story_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_story_timers_tenant_member",
                schema: "projects",
                table: "project_story_timers",
                columns: new[] { "tenant_id", "member_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_time_entries_story_id",
                schema: "projects",
                table: "project_time_entries",
                column: "story_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_time_entries_tenant_project",
                schema: "projects",
                table: "project_time_entries",
                columns: new[] { "tenant_id", "project_id" });

            migrationBuilder.CreateIndex(
                name: "IX_project_time_entries_tenant_story",
                schema: "projects",
                table: "project_time_entries",
                columns: new[] { "tenant_id", "story_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_story_timers",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "project_time_entries",
                schema: "projects");
        }
    }
}
