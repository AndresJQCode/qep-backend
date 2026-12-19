using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryNumberCounter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "last_story_number",
                schema: "projects",
                table: "projects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Deja el contador en el número más alto que ya tiene cada proyecto. Sólo escribe la columna recién creada (nace en 0, no
            // pisa ningún valor guardado) y no toca ninguna otra columna ni ninguna historia.
            migrationBuilder.Sql(
                """
                UPDATE projects.projects AS p
                SET last_story_number = s.max_number
                FROM (
                    SELECT project_id, MAX(number) AS max_number
                    FROM projects.project_stories
                    GROUP BY project_id
                ) AS s
                WHERE s.project_id = p.id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_story_number",
                schema: "projects",
                table: "projects");
        }
    }
}
