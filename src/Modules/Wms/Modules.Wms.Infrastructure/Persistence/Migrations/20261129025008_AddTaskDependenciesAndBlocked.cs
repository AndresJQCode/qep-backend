using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskDependenciesAndBlocked : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.AddColumn<string>(
                name: "blocked_reason",
                schema: "wms",
                table: "tasks",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "task_dependencies",
                schema: "wms",
                columns: table => new
                {
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    depends_on_task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_dependencies", x => new { x.task_id, x.depends_on_task_id });
                    table.CheckConstraint("CK_task_dependencies_distinct", "task_id <> depends_on_task_id");
                    table.ForeignKey(
                        name: "FK_task_dependencies_depends_on",
                        column: x => x.depends_on_task_id,
                        principalSchema: "wms",
                        principalTable: "tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_task_dependencies_task",
                        column: x => x.task_id,
                        principalSchema: "wms",
                        principalTable: "tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_blocked",
                schema: "wms",
                table: "tasks",
                sql: "status <> 'Blocked' OR blocked_reason IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks",
                sql: "status IN ('Planned','Ready','Assigned','InProgress','Done','Cancelled','Blocked')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway','Replenish')");

            migrationBuilder.CreateIndex(
                name: "IX_task_dependencies_depends_on",
                schema: "wms",
                table: "task_dependencies",
                column: "depends_on_task_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Aditiva y sin relleno (expand/contract, spec T5 §8). Este Down sólo es válido mientras no existan tareas Replenish ni tareas
            // Blocked: los CHECK vuelven a su forma anterior y no borra datos, así que con filas de esos valores el rollback falla a
            // propósito. Antes de revertir el código se cancelan los pedidos de salida (sus Replenish) y las tareas Blocked.

            migrationBuilder.DropTable(
                name: "task_dependencies",
                schema: "wms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_blocked",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "blocked_reason",
                schema: "wms",
                table: "tasks");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_status",
                schema: "wms",
                table: "tasks",
                sql: "status IN ('Planned','Ready','Assigned','InProgress','Done','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway')");
        }
    }
}
