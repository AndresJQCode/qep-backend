using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryDependencies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_story_dependencies",
                schema: "projects",
                columns: table => new
                {
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    depends_on_story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_story_dependencies", x => new { x.story_id, x.depends_on_story_id });
                    table.ForeignKey(
                        name: "FK_project_story_dependencies_depends_on",
                        column: x => x.depends_on_story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_story_dependencies_story",
                        column: x => x.story_id,
                        principalSchema: "projects",
                        principalTable: "project_stories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_story_dependencies_depends_on",
                schema: "projects",
                table: "project_story_dependencies",
                column: "depends_on_story_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_story_dependencies",
                schema: "projects");
        }
    }
}
