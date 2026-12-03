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

            migrationBuilder.AddCheckConstraint(
                name: "CK_recurring_concepts_frequency",
                schema: "payroll",
                table: "recurring_concepts",
                sql: "frequency IN ('EveryHalf','FirstHalf','SecondHalf')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
