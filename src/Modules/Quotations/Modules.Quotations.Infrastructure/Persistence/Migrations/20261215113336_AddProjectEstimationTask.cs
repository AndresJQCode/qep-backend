using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectEstimationTask : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "project_estimation_task_id",
                schema: "quotations",
                table: "quotations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotations_tenant_estimation_task",
                schema: "quotations",
                table: "quotations",
                columns: new[] { "tenant_id", "project_estimation_task_id" },
                unique: true,
                filter: "project_estimation_task_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_quotations_tenant_estimation_task",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_estimation_task_id",
                schema: "quotations",
                table: "quotations");
        }
    }
}
