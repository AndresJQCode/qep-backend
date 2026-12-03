using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecurringFrequencyAndPeriodNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "frequency",
                schema: "payroll",
                table: "recurring_concepts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "EveryHalf");

            migrationBuilder.CreateTable(
                name: "period_notes",
                schema: "payroll",
                columns: table => new
                {
                    period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_period_notes", x => new { x.period_id, x.employee_id });
                    table.ForeignKey(
                        name: "FK_period_notes_periods_period_id",
                        column: x => x.period_id,
                        principalSchema: "payroll",
                        principalTable: "periods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_recurring_concepts_frequency",
                schema: "payroll",
                table: "recurring_concepts",
                sql: "frequency IN ('EveryHalf','FirstHalf','SecondHalf')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "period_notes",
                schema: "payroll");

            migrationBuilder.DropCheckConstraint(
                name: "CK_recurring_concepts_frequency",
                schema: "payroll",
                table: "recurring_concepts");

            migrationBuilder.DropColumn(
                name: "frequency",
                schema: "payroll",
                table: "recurring_concepts");
        }
    }
}
