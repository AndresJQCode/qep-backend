using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUrgentFreeTaskPushToSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "urgent_free_task_push",
                schema: "wms",
                table: "settings",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValueSql: "'Off'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_settings_urgent_free_task_push",
                schema: "wms",
                table: "settings",
                sql: "urgent_free_task_push IN ('Off','WarehouseOperators')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_settings_urgent_free_task_push",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "urgent_free_task_push",
                schema: "wms",
                table: "settings");
        }
    }
}
