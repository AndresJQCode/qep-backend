using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRfidCountTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rfid_count_tasks",
                schema: "wms",
                columns: table => new
                {
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rfid_count_line_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rfid_count_tasks", x => new { x.rfid_count_line_id, x.task_id });
                    table.ForeignKey(
                        name: "FK_rfid_count_tasks_line",
                        column: x => x.rfid_count_line_id,
                        principalSchema: "wms",
                        principalTable: "rfid_count_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_rfid_count_tasks_task",
                        column: x => x.task_id,
                        principalSchema: "wms",
                        principalTable: "tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rfid_count_tasks_task",
                schema: "wms",
                table: "rfid_count_tasks",
                column: "task_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rfid_count_tasks",
                schema: "wms");
        }
    }
}
