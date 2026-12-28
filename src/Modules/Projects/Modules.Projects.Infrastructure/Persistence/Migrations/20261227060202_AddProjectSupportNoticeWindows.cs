using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectSupportNoticeWindows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_support_notice_windows",
                schema: "projects",
                columns: table => new
                {
                    closing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    notify_from = table.Column<DateOnly>(type: "date", nullable: true),
                    notify_until = table.Column<DateOnly>(type: "date", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_support_notice_windows", x => x.closing_id);
                    table.ForeignKey(
                        name: "FK_project_support_notice_windows_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "projects",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_support_notice_windows_project_id",
                schema: "projects",
                table: "project_support_notice_windows",
                column: "project_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_support_notice_windows",
                schema: "projects");
        }
    }
}
