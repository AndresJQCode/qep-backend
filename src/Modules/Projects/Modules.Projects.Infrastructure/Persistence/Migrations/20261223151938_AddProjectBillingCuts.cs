using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectBillingCuts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_billing_cuts",
                schema: "projects",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    handled_through = table.Column<DateOnly>(type: "date", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_billing_cuts", x => x.project_id);
                    table.ForeignKey(
                        name: "FK_project_billing_cuts_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "projects",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Spec 2026-12-23 (tarjeta 653): los proyectos que ya existen empiezan en su siguiente corte. Dos días antes de la fecha UTC cubre,
            // con cualquier zona horaria, un corte que termine la noche del despliegue y evita que nazcan de una vez los de todos los cortes
            // pasados. Sólo inserta filas en la tabla nueva: no cambia ni borra nada.
            migrationBuilder.Sql(
                """
                INSERT INTO projects.project_billing_cuts (project_id, tenant_id, handled_through, updated_at)
                SELECT id, tenant_id, (now() AT TIME ZONE 'UTC')::date - 2, now()
                FROM projects.projects;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_billing_cuts",
                schema: "projects");
        }
    }
}
