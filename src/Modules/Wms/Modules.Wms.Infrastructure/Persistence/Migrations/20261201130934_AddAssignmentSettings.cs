using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAssignmentSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "inactivity_minutes",
                schema: "wms",
                table: "settings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)30);

            migrationBuilder.AddColumn<short>(
                name: "signal_lost_minutes",
                schema: "wms",
                table: "settings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)10);

            migrationBuilder.CreateTable(
                name: "task_assignment_modes",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_assignment_modes", x => new { x.tenant_id, x.task_type });
                    table.CheckConstraint("CK_task_assignment_modes_mode", "mode IN ('Automatic','Manual','Free')");
                    table.CheckConstraint("CK_task_assignment_modes_type", "task_type IN ('Move','Count','Putaway','Replenish')");
                    table.ForeignKey(
                        name: "FK_task_assignment_modes_settings",
                        column: x => x.tenant_id,
                        principalSchema: "wms",
                        principalTable: "settings",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_settings_inactivity_minutes",
                schema: "wms",
                table: "settings",
                sql: "inactivity_minutes BETWEEN 5 AND 240");

            migrationBuilder.AddCheckConstraint(
                name: "CK_settings_signal_lost_minutes",
                schema: "wms",
                table: "settings",
                sql: "signal_lost_minutes BETWEEN 2 AND 60");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_assignment_modes",
                schema: "wms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_settings_inactivity_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_settings_signal_lost_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "inactivity_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "signal_lost_minutes",
                schema: "wms",
                table: "settings");
        }
    }
}
