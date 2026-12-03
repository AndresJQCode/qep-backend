using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOccasionalAndAlreadyPaid : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "already_paid",
                schema: "payroll",
                table: "period_inputs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "occasional",
                schema: "payroll",
                table: "period_inputs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "default_occasional",
                schema: "payroll",
                table: "concepts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_period_inputs_marks",
                schema: "payroll",
                table: "period_inputs",
                sql: "(kind = 'Income' OR (NOT occasional AND NOT already_paid)) AND (NOT occasional OR salary_constitutive IS FALSE)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_period_inputs_marks",
                schema: "payroll",
                table: "period_inputs");

            migrationBuilder.DropColumn(
                name: "already_paid",
                schema: "payroll",
                table: "period_inputs");

            migrationBuilder.DropColumn(
                name: "occasional",
                schema: "payroll",
                table: "period_inputs");

            migrationBuilder.DropColumn(
                name: "default_occasional",
                schema: "payroll",
                table: "concepts");
        }
    }
}
